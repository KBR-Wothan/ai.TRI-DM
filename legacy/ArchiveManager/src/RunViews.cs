using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>
    /// Fenster „Probelauf“: nach dem Ende eines Probelaufs die Zähler und die geplanten Änderungen (RunReport.Planned) –
    /// neu, geändert, gelöscht –, ohne etwas zu ändern. Ist der Probelauf gescheitert, steht der Grund oben. Die Liste wird
    /// virtuell gefüllt (Probeläufe können sehr viele Dateien planen). Nur Darstellung.
    /// </summary>
    public sealed class ProbeForm : Form
    {
        readonly List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>();

        public ProbeForm(RunReport r)
        {
            Text = L.F("Probelauf: {0} → {1}", r.JobName, r.TargetName);
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false; ShowInTaskbar = false;
            Size = new Size(820, 560); MinimumSize = new Size(560, 360);

            foreach (string line in r.Planned)
            {
                string rel, kind = BackupStatus.PlannedKind(line, out rel);
                rows.Add(new KeyValuePair<string, string>(kind, rel));
            }

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            bool failed = r.Result != RunResult.Ok && r.Result != RunResult.Warnings;
            var head = new Label { AutoSize = true, Margin = new Padding(0, 0, 0, 4), Font = new Font(Font, FontStyle.Bold) };
            head.Text = r.Cancelled ? L.T("Der Probelauf wurde abgebrochen.")
                : failed ? L.T("Der Probelauf ist gescheitert:") + " " + BackupLog.ResultText(r.Result)
                : L.T("Geplante Änderungen:") + " " + PlanCounts(r);
            if (failed && !r.Cancelled) head.ForeColor = Color.FromArgb(180, 0, 0);
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(head);

            var note = new Label { AutoSize = true, MaximumSize = new Size(780, 0), Margin = new Padding(0, 0, 0, 8), ForeColor = SystemColors.GrayText };
            note.Text = L.T("Der Probelauf hat nichts verändert – weder am Ziel noch im lokalen Stand. „Jetzt sichern“ führt diese Änderungen aus.");
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(note);

            // Fehler und Warnungen des Probelaufs (z. B. Ziel nicht erreichbar, Quelle nicht lesbar)
            var problems = new List<string>();
            foreach (string e in r.Errors) if (!(r.Cancelled && e == L.T("Abgebrochen."))) problems.Add("✖ " + e);
            foreach (string w in r.Warnings) problems.Add("⚠ " + w);
            if (problems.Count > 0)
            {
                var box = new TextBox { ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
                box.Text = string.Join("\r\n", problems);
                box.Height = Math.Min(120, (Font.Height + 2) * Math.Min(problems.Count, 6) + 8);
                root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                root.Controls.Add(box);
            }

            if (rows.Count > 0)
            {
                var grid = UiUtil.Grid(true);
                grid.ReadOnly = true; grid.MultiSelect = true;
                grid.Columns.Add(UiUtil.Col("Änderung", 110, true));
                var colFile = UiUtil.Col("Datei", 600, true); colFile.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                grid.Columns.Add(colFile);
                foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
                grid.CellValueNeeded += delegate (object s, DataGridViewCellValueEventArgs e)
                {
                    if (e.RowIndex < 0 || e.RowIndex >= rows.Count) return;
                    e.Value = e.ColumnIndex == 0 ? rows[e.RowIndex].Key : rows[e.RowIndex].Value;
                };
                grid.RowCount = rows.Count;
                root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                root.Controls.Add(grid);
            }
            else
            {
                var empty = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, BackColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle };
                empty.Text = failed || r.Cancelled ? L.T("Keine geplanten Änderungen ermittelt.") : L.T("Keine Änderungen – das Ziel ist auf dem Stand der Quelle.");
                root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                root.Controls.Add(empty);
            }

            var bottom = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
            var close = UiUtil.Btn("Schließen", delegate { Close(); });
            bottom.Controls.Add(close);
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(bottom);

            Controls.Add(root);
            CancelButton = close;
        }

        /// <summary>„12 neu · 3 geändert · 1 gelöscht“ (immer alle drei Zähler, auch 0).</summary>
        static string PlanCounts(RunReport r)
        {
            return L.F("{0} neu", r.New.ToString("N0")) + " · " + L.F("{0} geändert", r.Changed.ToString("N0")) + " · " + L.F("{0} gelöscht", r.Deleted.ToString("N0"));
        }
    }

    /// <summary>Lesefenster für ein Protokoll (Text aus der Datei); „Im Ordner zeigen“ öffnet den Explorer. Nur Darstellung.</summary>
    public sealed class LogForm : Form
    {
        public LogForm(string title, string path)
        {
            Text = title;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false; ShowInTaskbar = false;
            Size = new Size(820, 600); MinimumSize = new Size(480, 320);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // feste Höhe, Breite der Spalte: ein langer Pfad endet mit „…“ statt das Fenster zu sprengen (ganz im Tooltip)
            var where = new Label { AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, Height = Font.Height + 4, Margin = new Padding(0, 0, 0, 6), ForeColor = SystemColors.GrayText };
            where.Text = path ?? "";
            var tip = UiUtil.Tip();
            tip.SetToolTip(where, path ?? "");
            root.Controls.Add(where, 0, 0);

            var box = new TextBox { ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill };
            box.BackColor = SystemColors.Window;
            box.Font = new Font(@"Consolas", 9.5f);
            string text;
            try { text = File.ReadAllText(path); }
            catch (Exception ex) { text = L.T("Das Protokoll ist nicht lesbar:") + "\r\n" + ex.Message; }
            box.Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            box.Select(0, 0);
            root.Controls.Add(box, 0, 1);

            var bottom = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
            var close = UiUtil.Btn("Schließen", delegate { Close(); });
            var folder = UiUtil.Btn("Im Ordner zeigen", delegate { UiUtil.ShowInExplorer(path); });
            bottom.Controls.Add(close); bottom.Controls.Add(folder);
            root.Controls.Add(bottom, 0, 2);

            Controls.Add(root);
            CancelButton = close;
        }
    }
}
