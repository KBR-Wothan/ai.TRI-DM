using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace ToxArchiv
{
    static class UiUtil
    {
        public static void Buffer(DataGridView g)
        {
            typeof(DataGridView).GetProperty("DoubleBuffered", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(g, true, null);
        }

        public static DataGridView Grid(bool virtualMode)
        {
            var g = new DataGridView();
            g.Dock = DockStyle.Fill;
            g.VirtualMode = virtualMode;
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.AllowUserToResizeRows = false;
            g.RowHeadersVisible = false;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            g.BackgroundColor = SystemColors.Window;
            g.BorderStyle = BorderStyle.FixedSingle;
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            g.ColumnHeadersHeight = g.Font.Height + 12;
            g.RowTemplate.Height = g.Font.Height + 8;
            g.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(246, 248, 250);
            Buffer(g);
            return g;
        }

        public static DataGridViewTextBoxColumn Col(string header, int width, bool readOnly)
        {
            var c = new DataGridViewTextBoxColumn();
            c.HeaderText = L.T(header); c.Width = width; c.ReadOnly = readOnly;
            c.SortMode = DataGridViewColumnSortMode.Programmatic;
            return c;
        }

        public static DataGridViewCheckBoxColumn Chk(string header, int width)
        {
            var c = new DataGridViewCheckBoxColumn();
            c.HeaderText = L.T(header); c.Width = width;
            return c;
        }

        public static Label Lbl(string text)
        {
            var l = new Label();
            l.Text = L.T(text); l.AutoSize = true; l.Margin = new Padding(3, 7, 0, 3);
            return l;
        }

        /// <summary>Meldungsfenster; Text und Titel werden übersetzt, sofern sie als Ganzes in der Sprachdatei stehen.</summary>
        public static DialogResult Box(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            return MessageBox.Show(owner, L.T(text), L.T(caption), buttons, icon);
        }

        public static DialogResult Box(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton def)
        {
            return MessageBox.Show(owner, L.T(text), L.T(caption), buttons, icon, def);
        }

        public static Button Btn(string text, EventHandler click)
        {
            var b = new Button();
            b.Text = L.T(text); b.AutoSize = true; b.AutoSizeMode = AutoSizeMode.GrowAndShrink; b.Padding = new Padding(6, 2, 6, 2);
            b.Margin = new Padding(3, 3, 3, 3);
            if (click != null) b.Click += click;
            return b;
        }

        public static FlowLayoutPanel Flow()
        {
            var f = new FlowLayoutPanel();
            f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink; f.Dock = DockStyle.Fill; f.WrapContents = true; f.Margin = new Padding(0);
            return f;
        }

        /// <summary>Beschriftung und Eingabefeld als Einheit, damit sie beim Umbruch zusammenbleiben.</summary>
        public static Control Pair(string label, Control c, ToolTip tip, string hint)
        {
            var f = new FlowLayoutPanel();
            f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink; f.WrapContents = false; f.Margin = new Padding(6, 0, 0, 0);
            var l = Lbl(label);
            f.Controls.Add(l); f.Controls.Add(c);
            if (tip != null && hint != null) { Hint(tip, l, hint); Hint(tip, c, hint); }
            return f;
        }

        /// <summary>Tooltip, der lange genug stehen bleibt, um auch längere Erklärungen zu lesen.</summary>
        public static ToolTip Tip()
        {
            var t = new ToolTip();
            t.AutoPopDelay = 30000; t.InitialDelay = 400; t.ReshowDelay = 100; t.ShowAlways = true;
            return t;
        }

        /// <summary>Setzt die Mouseover-Erklärung für ein Element samt seiner inneren Teile (z. B. das Textfeld eines Zahlenfelds).</summary>
        public static void Hint(ToolTip tip, Control c, string text)
        {
            string w = Wrap(L.T(text ?? ""), 80);
            tip.SetToolTip(c, w);
            foreach (Control k in c.Controls) Hint(tip, k, text);
        }

        static string Wrap(string text, int width)
        {
            var sb = new System.Text.StringBuilder();
            foreach (string para in text.Replace("\r\n", "\n").Split('\n'))
            {
                if (sb.Length > 0) sb.Append("\r\n");
                int len = 0;
                foreach (string word in para.Split(' '))
                {
                    if (len > 0 && len + 1 + word.Length > width) { sb.Append("\r\n"); len = 0; }
                    if (len > 0) { sb.Append(' '); len++; }
                    sb.Append(word); len += word.Length;
                }
            }
            return sb.ToString();
        }

        public static void ShowInExplorer(string path)
        {
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch (Exception) { }
        }
    }

    /// <summary>Filterbare, sortierbare Tabelle für Befunde und Ergebnisse.</summary>
    public class RecView : UserControl
    {
        /// <summary>Filtereintrag: intern der deutsche Schlüssel, angezeigt wird die Übersetzung.</summary>
        class Opt
        {
            public readonly string Key;
            readonly string text;
            public Opt(string key) { Key = key; text = key == null ? L.T("(alle)") : L.T(key); }
            public override string ToString() { return text; }
        }

        static string KeyOf(ComboBox cb) { var o = cb.SelectedItem as Opt; return o == null ? null : o.Key; }

        List<Rec> data = new List<Rec>();
        List<Rec> view = new List<Rec>();
        readonly ComboBox cbCat = new ComboBox(), cbProb = new ComboBox(), cbTyp = new ComboBox();
        readonly TextBox txt = new TextBox();
        readonly Label lblCount = UiUtil.Lbl("");
        readonly DataGridView grid;
        readonly Timer timer = new Timer();
        bool loading;
        int sortCol = -1; bool sortAsc = true;
        readonly Func<Rec, string>[] getters;

        public RecView()
        {
            var layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill; layout.ColumnCount = 1; layout.RowCount = 2;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var bar = UiUtil.Flow();
            foreach (ComboBox c in new[] { cbCat, cbProb, cbTyp }) { c.DropDownStyle = ComboBoxStyle.DropDownList; c.SelectedIndexChanged += delegate { if (!loading) Apply(); }; }
            cbCat.Width = 170; cbProb.Width = 240; cbTyp.Width = 110; txt.Width = 240;
            cbProb.DropDownWidth = 320;
            var tip = UiUtil.Tip();
            bar.Controls.Add(UiUtil.Pair("Kategorie:", cbCat, tip, "Zeigt nur Befunde einer Kategorie: Datenmüll, Namensproblem, Struktur oder Hinweis."));
            bar.Controls.Add(UiUtil.Pair("Problem:", cbProb, tip, "Zeigt nur Befunde mit genau diesem Problem, z. B. „Überlanger Dateiname“."));
            bar.Controls.Add(UiUtil.Pair("Dateityp:", cbTyp, tip, "Zeigt nur Befunde mit dieser Dateiendung."));
            bar.Controls.Add(UiUtil.Pair("Pfad/Name enthält:", txt, tip, "Zeigt nur Befunde, deren Name oder Ordner diesen Text enthält. Groß-/Kleinschreibung spielt keine Rolle."));
            var btnReset = UiUtil.Btn("Filter zurücksetzen", delegate { ResetFilter(); });
            UiUtil.Hint(tip, btnReset, "Hebt alle Filter auf und zeigt wieder alle Befunde.");
            bar.Controls.Add(btnReset);
            UiUtil.Hint(tip, lblCount, "Anzahl der Befunde, die mit den aktuellen Filtern angezeigt werden.");
            bar.Controls.Add(lblCount);
            txt.TextChanged += delegate { timer.Stop(); timer.Start(); };
            timer.Interval = 300;
            timer.Tick += delegate { timer.Stop(); Apply(); };

            getters = new Func<Rec, string>[]
            {
                r => L.T(r.Cat), r => L.T(r.Problem), r => r.Name, r => L.T(r.Typ), r => r.IsDir ? "" : Fmt.Size(r.Size),
                r => r.Dir, r => r.Detail, r => r.Status, r => r.NewPath
            };
            grid = UiUtil.Grid(true);
            grid.ReadOnly = true;
            string[] heads = { "Kategorie", "Problem", "Name", "Typ", "Größe", "Ordner", "Detail", "Status", "Neuer Pfad" };
            int[] widths = { 120, 190, 260, 70, 80, 330, 300, 200, 300 };
            for (int i = 0; i < heads.Length; i++) grid.Columns.Add(UiUtil.Col(heads[i], widths[i], true));
            grid.Columns[4].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            grid.CellValueNeeded += delegate (object s, DataGridViewCellValueEventArgs e)
            {
                if (e.RowIndex >= 0 && e.RowIndex < view.Count) e.Value = getters[e.ColumnIndex](view[e.RowIndex]);
            };
            grid.ColumnHeaderMouseClick += delegate (object s, DataGridViewCellMouseEventArgs e)
            {
                if (sortCol == e.ColumnIndex) sortAsc = !sortAsc; else { sortCol = e.ColumnIndex; sortAsc = true; }
                Apply();
            };
            var menu = new ContextMenuStrip();
            menu.Items.Add(L.T("Im Explorer anzeigen"), null, delegate { Rec r = Current(); if (r != null) UiUtil.ShowInExplorer(r.FullPath); });
            menu.Items.Add(L.T("Pfad kopieren"), null, delegate { Rec r = Current(); if (r != null) try { Clipboard.SetText(r.FullPath); } catch (Exception) { } });
            menu.Items.Add(new ToolStripSeparator());
            ToolStripItem miDel = menu.Items.Add(L.T("In Quarantäne verschieben") + "…", null, delegate { FireDelete(false); });
            ToolStripItem miKill = menu.Items.Add(L.T("Endgültig löschen") + "…", null, delegate { FireDelete(true); });
            ((ToolStripMenuItem)miDel).ShortcutKeyDisplayString = L.T("Entf");
            ((ToolStripMenuItem)miKill).ShortcutKeyDisplayString = L.T("Umschalt+Entf");
            ToolStripItem miRep = menu.Items.Add(L.T("Namen reparieren") + "…", null, delegate
            {
                var sel = Selected().Where(r => r.Cat == C.Name).ToList();
                if (sel.Count > 0 && RepairRequested != null) RepairRequested(sel);
            });
            ToolStripItem miShort = menu.Items.Add(L.T("Dateinamen kürzen") + "…", null, delegate
            {
                var sel = Selected().Where(r => r.Problem == P.LongName).ToList();
                if (sel.Count > 0 && ShortenRequested != null) ShortenRequested(sel);
            });
            menu.Opening += delegate
            {
                int k = Selected().Count(r => r.Problem == P.LongName);
                miShort.Visible = k > 0;
                miShort.Text = k == 1 ? L.T("Dateinamen kürzen") + "…" : L.F("Dateinamen kürzen ({0} Einträge)", k.ToString("N0")) + "…";
                int d = Selected().Count;
                miDel.Text = (d > 1 ? L.F("In Quarantäne verschieben ({0} Einträge)", d.ToString("N0")) : L.T("In Quarantäne verschieben")) + "…";
                miKill.Text = (d > 1 ? L.F("Endgültig löschen ({0} Einträge)", d.ToString("N0")) : L.T("Endgültig löschen")) + "…";
                // nur anbieten, wenn unter den markierten Einträgen Namensprobleme sind (z. B. Umlaut-Kodierung)
                int n = Selected().Count(r => r.Cat == C.Name);
                miRep.Visible = n > 0;
                miRep.Text = n == 1 ? L.T("Namen reparieren") + "…" : L.F("Namen reparieren ({0} Einträge)", n.ToString("N0")) + "…";
            };
            grid.ContextMenuStrip = menu;
            grid.CellMouseDown += delegate (object s, DataGridViewCellMouseEventArgs e)
            {
                // Rechtsklick auf eine bereits markierte Zeile darf die Mehrfachauswahl nicht aufheben
                if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && !grid.Rows[e.RowIndex].Selected)
                    grid.CurrentCell = grid.Rows[e.RowIndex].Cells[Math.Max(0, e.ColumnIndex)];
            };
            grid.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Delete) { e.Handled = true; FireDelete(e.Shift); }
            };

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(grid, 0, 1);
            Controls.Add(layout);
        }

        Rec Current()
        {
            if (grid.CurrentCell == null) return null;
            int i = grid.CurrentCell.RowIndex;
            return i >= 0 && i < view.Count ? view[i] : null;
        }

        /// <summary>Wird ausgelöst, wenn die markierten Einträge entfernt werden sollen (true = endgültig löschen, false = in Quarantäne).</summary>
        public event Action<List<Rec>, bool> DeleteRequested;
        /// <summary>Wird ausgelöst, wenn die Namen der markierten Einträge repariert werden sollen (nur Kategorie Namensproblem).</summary>
        public event Action<List<Rec>> RepairRequested;
        /// <summary>Wird ausgelöst, wenn die markierten überlangen Dateinamen gekürzt werden sollen.</summary>
        public event Action<List<Rec>> ShortenRequested;
        void FireDelete(bool permanent)
        {
            var sel = Selected();
            if (sel.Count > 0 && DeleteRequested != null) DeleteRequested(sel, permanent);
        }

        public List<Rec> Selected()
        {
            var idx = new List<int>();
            foreach (DataGridViewRow row in grid.SelectedRows) idx.Add(row.Index);
            idx.Sort();
            var res = new List<Rec>();
            foreach (int i in idx) if (i >= 0 && i < view.Count) res.Add(view[i]);
            return res;
        }

        /// <summary>Tauscht die Daten aus und behält Filter und Sortierung bei, soweit sie noch passen.</summary>
        public void SetDataKeepFilter(List<Rec> recs)
        {
            string cat = KeyOf(cbCat), prob = KeyOf(cbProb), typ = KeyOf(cbTyp);
            string q = txt.Text; int sc = sortCol; bool sa = sortAsc;
            data = recs ?? new List<Rec>();
            loading = true;
            Fill(cbCat, data.Select(r => r.Cat).Distinct().OrderBy(x => x));
            Fill(cbProb, data.Select(r => r.Problem).Distinct().OrderBy(x => x));
            Fill(cbTyp, data.Select(r => r.Typ).Distinct().OrderBy(x => x));
            Select(cbCat, cat); Select(cbProb, prob); Select(cbTyp, typ);
            txt.Text = q;
            timer.Stop();
            sortCol = sc; sortAsc = sa;
            loading = false;
            Apply();
        }

        static void Fill(ComboBox cb, IEnumerable<string> values)
        {
            cb.BeginUpdate();
            cb.Items.Clear();
            cb.Items.Add(new Opt(null));
            foreach (Opt o in values.Select(v => new Opt(v)).OrderBy(o => o.ToString(), StringComparer.CurrentCultureIgnoreCase)) cb.Items.Add(o);
            cb.SelectedIndex = 0;
            cb.EndUpdate();
        }

        public void SetData(List<Rec> recs)
        {
            data = recs ?? new List<Rec>();
            loading = true;
            Fill(cbCat, data.Select(r => r.Cat).Distinct().OrderBy(x => x));
            Fill(cbProb, data.Select(r => r.Problem).Distinct().OrderBy(x => x));
            Fill(cbTyp, data.Select(r => r.Typ).Distinct().OrderBy(x => x));
            txt.Text = "";
            timer.Stop();
            sortCol = -1;
            loading = false;
            Apply();
        }

        public void ResetFilter()
        {
            loading = true;
            cbCat.SelectedIndex = 0; cbProb.SelectedIndex = 0; cbTyp.SelectedIndex = 0; txt.Text = "";
            timer.Stop();
            loading = false;
            Apply();
        }

        static void Select(ComboBox cb, string value)
        {
            int i = 0;
            if (value != null)
                for (int k = 1; k < cb.Items.Count; k++) if (((Opt)cb.Items[k]).Key == value) { i = k; break; }
            cb.SelectedIndex = i;
        }

        public void SetFilter(string cat, string problem)
        {
            loading = true;
            Select(cbCat, cat); Select(cbProb, problem);
            loading = false;
            Apply();
        }

        void Apply()
        {
            string cat = KeyOf(cbCat), prob = KeyOf(cbProb), typ = KeyOf(cbTyp);
            string q = txt.Text.Trim();
            var v = new List<Rec>();
            foreach (Rec r in data)
            {
                if (cat != null && r.Cat != cat) continue;
                if (prob != null && r.Problem != prob) continue;
                if (typ != null && r.Typ != typ) continue;
                if (q.Length > 0 && r.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && r.Dir.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                v.Add(r);
            }
            if (sortCol >= 0)
            {
                int col = sortCol; int sign = sortAsc ? 1 : -1;
                if (col == 4) v.Sort((a, b) => sign * a.Size.CompareTo(b.Size));
                else { var g = getters[col]; v.Sort((a, b) => sign * string.Compare(g(a), g(b), StringComparison.CurrentCultureIgnoreCase)); }
            }
            for (int i = 0; i < grid.Columns.Count; i++)
                grid.Columns[i].HeaderCell.SortGlyphDirection = i == sortCol ? (sortAsc ? SortOrder.Ascending : SortOrder.Descending) : SortOrder.None;
            view = v;
            grid.RowCount = 0;
            grid.RowCount = v.Count;
            grid.Invalidate();
            lblCount.Text = v.Count == data.Count ? L.F("{0} Einträge", v.Count.ToString("N0")) : L.F("{0} von {1} Einträgen", v.Count.ToString("N0"), data.Count.ToString("N0"));
        }
    }

    /// <summary>Vorschläge zum Umbenennen: einzeln oder im Paket bestätigen, neuen Namen bei Bedarf ändern.</summary>
    public class ProposalForm : Form
    {
        readonly List<Proposal> all;
        List<Proposal> view;
        readonly DataGridView grid;
        readonly TextBox txt = new TextBox();
        readonly Label lblCount = UiUtil.Lbl("");
        readonly Timer timer = new Timer();

        readonly bool pathMode;

        public ProposalForm(string title, string hint, List<Proposal> props) : this(title, hint, props, null, false) { }

        /// <summary>heads = eigene Spaltenüberschriften (5 Stück); pathMode = der neue Wert ist ein vollständiger Pfad statt eines Namens.</summary>
        public ProposalForm(string title, string hint, List<Proposal> props, string[] heads, bool pathMode)
        {
            all = props; view = props; this.pathMode = pathMode;
            if (heads == null) heads = new[] { "Ausführen", "Alter Name", "Neuer Name (änderbar)", "Grund", "Ordner" };
            Text = title;
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1150, 650);
            MinimizeBox = false; ShowInTaskbar = false;

            var layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill; layout.ColumnCount = 1; layout.RowCount = 4; layout.Padding = new Padding(8);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var lh = new Label();
            lh.Text = hint; lh.AutoSize = true; lh.MaximumSize = new Size(1100, 0); lh.Margin = new Padding(3, 0, 3, 6);
            layout.Controls.Add(lh, 0, 0);

            var bar = UiUtil.Flow();
            txt.Width = 260;
            var tip = UiUtil.Tip();
            var lt = UiUtil.Lbl("Pfad/Name enthält:");
            UiUtil.Hint(tip, lt, "Zeigt nur Vorschläge, deren Name oder Ordner diesen Text enthält.");
            UiUtil.Hint(tip, txt, "Zeigt nur Vorschläge, deren Name oder Ordner diesen Text enthält.");
            bar.Controls.Add(lt); bar.Controls.Add(txt);
            var bAll = UiUtil.Btn("Alle angezeigten markieren", delegate { SetAll(true); });
            UiUtil.Hint(tip, bAll, "Setzt das Häkchen „Ausführen“ bei allen Vorschlägen, die gerade angezeigt werden.");
            var bNone = UiUtil.Btn("Markierung entfernen", delegate { SetAll(false); });
            UiUtil.Hint(tip, bNone, "Entfernt das Häkchen „Ausführen“ bei allen Vorschlägen, die gerade angezeigt werden.");
            bar.Controls.Add(bAll); bar.Controls.Add(bNone);
            UiUtil.Hint(tip, lblCount, "So viele Vorschläge sind zum Ausführen markiert.");
            bar.Controls.Add(lblCount);
            layout.Controls.Add(bar, 0, 1);

            grid = UiUtil.Grid(true);
            grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            grid.Columns.Add(UiUtil.Chk(heads[0], 70));
            grid.Columns.Add(UiUtil.Col(heads[1], pathMode ? 380 : 300, true));
            grid.Columns.Add(UiUtil.Col(heads[2], pathMode ? 380 : 300, false));
            grid.Columns.Add(UiUtil.Col(heads[3], pathMode ? 140 : 230, true));
            grid.Columns.Add(UiUtil.Col(heads[4], 400, true));
            grid.Columns[2].DefaultCellStyle.BackColor = Color.FromArgb(255, 253, 231);
            grid.CellValueNeeded += delegate (object s, DataGridViewCellValueEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= view.Count) return;
                Proposal p = view[e.RowIndex];
                switch (e.ColumnIndex)
                {
                    case 0: e.Value = p.Checked; break;
                    case 1: e.Value = p.OldName; break;
                    case 2: e.Value = p.NewName; break;
                    case 3: e.Value = (p.IsDir ? L.T("[Ordner]") + " " : "") + p.Reason; break;
                    case 4: e.Value = p.Dir; break;
                }
            };
            grid.CellValuePushed += delegate (object s, DataGridViewCellValueEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= view.Count) return;
                Proposal p = view[e.RowIndex];
                if (e.ColumnIndex == 0)
                {
                    bool want = e.Value is bool && (bool)e.Value;
                    if (want && string.Equals(p.NewName, p.OldName, StringComparison.Ordinal)) want = false;
                    p.Checked = want;
                }
                else if (e.ColumnIndex == 2)
                {
                    string v = Convert.ToString(e.Value ?? "").Trim();
                    if (pathMode ? PathCheck.Validate(Native.ParentOf(v.Trim('"')) ?? "").Path == null || v.Length < 4 : !Rules.IsValidName(v))
                        UiUtil.Box(this, pathMode ? "Bitte einen vollständigen Pfad zu einer vorhandenen Stelle angeben, z. B. D:\\Projekte\\Datei.xlsx." : "Dieser Name ist nicht zulässig (leer, unzulässige Zeichen wie \\ / : * ? \" < > |, reservierter Name oder Leerzeichen/Punkt am Ende).", "Neuer Name", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    else
                    {
                        p.NewName = v;
                        p.Checked = !string.Equals(p.NewName, p.OldName, StringComparison.Ordinal);
                        grid.InvalidateRow(e.RowIndex);
                    }
                }
                UpdateCount();
            };
            grid.CurrentCellDirtyStateChanged += delegate
            {
                if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            layout.Controls.Add(grid, 0, 2);

            var bottom = new FlowLayoutPanel();
            bottom.FlowDirection = FlowDirection.RightToLeft; bottom.AutoSize = true; bottom.Dock = DockStyle.Fill;
            var cancel = UiUtil.Btn("Abbrechen", null); cancel.DialogResult = DialogResult.Cancel;
            var ok = UiUtil.Btn("Markierte ausführen", delegate
            {
                grid.EndEdit();
                int n = all.Count(x => x.Checked);
                if (n == 0) { UiUtil.Box(this, "Es ist kein Vorschlag markiert.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                DialogResult = DialogResult.OK;
            });
            ok.Font = new Font(Font, FontStyle.Bold);
            UiUtil.Hint(tip, ok, pathMode ? "Stellt alle Verweise mit Häkchen auf das neue Ziel um. Verweise ohne Häkchen bleiben unverändert. Jede Änderung wird in einer CSV-Datei protokolliert und lässt sich über „Rückgängig…“ zurücknehmen."
                : "Benennt alle Einträge mit Häkchen um. Einträge ohne Häkchen bleiben unverändert. Jede Änderung wird in einer CSV-Datei protokolliert und lässt sich über „Rückgängig…“ zurücknehmen.");
            UiUtil.Hint(tip, cancel, "Schließt das Fenster, ohne etwas zu ändern.");
            grid.Columns[0].ToolTipText = L.T("Häkchen = dieser Vorschlag wird ausgeführt");
            grid.Columns[2].ToolTipText = L.T("Vorgeschlagener neuer Name – per Doppelklick änderbar");
            grid.Columns[3].ToolTipText = L.T("Warum der Name geändert werden soll");
            bottom.Controls.Add(cancel); bottom.Controls.Add(ok);
            layout.Controls.Add(bottom, 0, 3);
            Controls.Add(layout);
            CancelButton = cancel;

            txt.TextChanged += delegate { timer.Stop(); timer.Start(); };
            timer.Interval = 300;
            timer.Tick += delegate { timer.Stop(); Apply(); };
            Apply();
        }

        void Apply()
        {
            grid.EndEdit();
            string q = txt.Text.Trim();
            view = q.Length == 0 ? all : all.Where(p => p.OldName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                || p.NewName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || p.Dir.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            grid.RowCount = 0;
            grid.RowCount = view.Count;
            UpdateCount();
        }

        void SetAll(bool on)
        {
            grid.EndEdit();
            foreach (Proposal p in view) p.Checked = on && !string.Equals(p.NewName, p.OldName, StringComparison.Ordinal);
            grid.Invalidate();
            UpdateCount();
        }

        void UpdateCount()
        {
            lblCount.Text = L.F("{0} Vorschläge, {1} markiert", all.Count.ToString("N0"), all.Count(x => x.Checked).ToString("N0"))
                + (view.Count != all.Count ? " " + L.F("({0} angezeigt)", view.Count.ToString("N0")) : "");
        }
    }

    /// <summary>Übergroße Dateien: je Datei löschen oder verschieben.</summary>
    public class BigFileForm : Form
    {
        readonly DataGridView grid;
        readonly TextBox txtTarget = new TextBox();
        readonly CheckBox cbKeep = new CheckBox();
        bool guard;
        public List<BigItem> Items = new List<BigItem>();

        public BigFileForm(List<Rec> recs, bool permanent)
        {
            Text = L.T("Übergroße Dateien bearbeiten");
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1200, 600);
            MinimizeBox = false; ShowInTaskbar = false;

            var layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill; layout.ColumnCount = 1; layout.RowCount = 4; layout.Padding = new Padding(8);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var lh = new Label();
            lh.AutoSize = true; lh.MaximumSize = new Size(1150, 0); lh.Margin = new Padding(3, 0, 3, 6);
            lh.Text = L.T("Pro Datei „Löschen“ oder „Verschieben“ ankreuzen. Dateien ohne Häkchen bleiben unverändert.") + " " +
                (permanent ? L.T("Löschen ist ENDGÜLTIG (Quarantäne ist ausgeschaltet).") : L.T("Gelöschte Dateien kommen in den Quarantäne-Ordner.")) + " " +
                L.T("Beim Verschieben auf ein anderes Laufwerk wird kopiert, per Prüfsumme verglichen und erst dann das Original entfernt.");
            layout.Controls.Add(lh, 0, 0);

            var bar = UiUtil.Flow();
            txtTarget.Width = 380;
            cbKeep.Text = L.T("Kompletten Ursprungspfad am Ziel mit anlegen"); cbKeep.AutoSize = true; cbKeep.Checked = true; cbKeep.Margin = new Padding(8, 6, 3, 3);
            var tip = UiUtil.Tip();
            var lt = UiUtil.Lbl("Standard-Zielordner:");
            string targetHint = "Ordner, in den übergroße Dateien verschoben werden, wenn in der Zeile kein eigener Zielordner steht.";
            UiUtil.Hint(tip, lt, targetHint); UiUtil.Hint(tip, txtTarget, targetHint);
            bar.Controls.Add(lt); bar.Controls.Add(txtTarget);
            var bBrowse = UiUtil.Btn("Durchsuchen…", delegate
            {
                using (var d = new FolderBrowserDialog())
                {
                    d.Description = L.T("Zielordner für übergroße Dateien");
                    if (d.ShowDialog(this) == DialogResult.OK) txtTarget.Text = d.SelectedPath;
                }
            });
            UiUtil.Hint(tip, bBrowse, "Standard-Zielordner in einem Auswahlfenster wählen.");
            bar.Controls.Add(bBrowse);
            UiUtil.Hint(tip, cbKeep, "An: Am Ziel wird der ursprüngliche Ordnerpfad nachgebildet, damit erkennbar bleibt, woher die Datei stammt. Aus: Die Datei landet direkt im Zielordner.");
            bar.Controls.Add(cbKeep);
            var bApply = UiUtil.Btn("Alle verschieben (Standard übernehmen)", delegate { ApplyDefault(); });
            UiUtil.Hint(tip, bApply, "Kreuzt bei allen Dateien „Verschieben“ an und trägt den Standard-Zielordner ein. Ausgeführt wird erst mit „Ausführen“.");
            bar.Controls.Add(bApply);
            layout.Controls.Add(bar, 0, 1);

            grid = UiUtil.Grid(false);
            grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            grid.Columns.Add(UiUtil.Col("Name", 260, true));
            grid.Columns.Add(UiUtil.Col("Größe", 80, true));
            grid.Columns.Add(UiUtil.Col("Ordner", 300, true));
            grid.Columns.Add(UiUtil.Chk("Löschen", 65));
            grid.Columns.Add(UiUtil.Chk("Verschieben", 85));
            grid.Columns.Add(UiUtil.Col("Zielordner (änderbar)", 280, false));
            grid.Columns.Add(UiUtil.Chk("Ursprungspfad anlegen", 140));
            grid.Columns[1].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            grid.Columns[5].DefaultCellStyle.BackColor = Color.FromArgb(255, 253, 231);
            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            foreach (Rec r in recs.OrderByDescending(x => x.Size))
            {
                int i = grid.Rows.Add(r.Name, Fmt.Size(r.Size), r.Dir, false, false, "", true);
                grid.Rows[i].Tag = r;
            }
            grid.CurrentCellDirtyStateChanged += delegate
            {
                if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            grid.CellValueChanged += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (guard || e.RowIndex < 0) return;
                guard = true;
                DataGridViewRow row = grid.Rows[e.RowIndex];
                if (e.ColumnIndex == 3 && true.Equals(row.Cells[3].Value)) row.Cells[4].Value = false;
                if (e.ColumnIndex == 4 && true.Equals(row.Cells[4].Value))
                {
                    row.Cells[3].Value = false;
                    if (Convert.ToString(row.Cells[5].Value).Trim().Length == 0)
                    {
                        row.Cells[5].Value = txtTarget.Text.Trim();
                        row.Cells[6].Value = cbKeep.Checked;
                    }
                }
                guard = false;
            };
            layout.Controls.Add(grid, 0, 2);

            var bottom = new FlowLayoutPanel();
            bottom.FlowDirection = FlowDirection.RightToLeft; bottom.AutoSize = true; bottom.Dock = DockStyle.Fill;
            var cancel = UiUtil.Btn("Abbrechen", null); cancel.DialogResult = DialogResult.Cancel;
            var ok = UiUtil.Btn("Ausführen", delegate { Collect(); });
            ok.Font = new Font(Font, FontStyle.Bold);
            UiUtil.Hint(tip, ok, "Löscht bzw. verschiebt alle angekreuzten Dateien. Dateien ohne Häkchen bleiben unverändert.");
            UiUtil.Hint(tip, cancel, "Schließt das Fenster, ohne etwas zu ändern.");
            bottom.Controls.Add(cancel); bottom.Controls.Add(ok);
            layout.Controls.Add(bottom, 0, 3);
            Controls.Add(layout);
            CancelButton = cancel;
        }

        void ApplyDefault()
        {
            grid.EndEdit();
            string t = txtTarget.Text.Trim();
            if (t.Length == 0) { UiUtil.Box(this, "Bitte zuerst einen Standard-Zielordner angeben.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            guard = true;
            foreach (DataGridViewRow row in grid.Rows)
            {
                row.Cells[3].Value = false; row.Cells[4].Value = true; row.Cells[5].Value = t; row.Cells[6].Value = cbKeep.Checked;
            }
            guard = false;
        }

        void Collect()
        {
            grid.EndEdit();
            var list = new List<BigItem>();
            foreach (DataGridViewRow row in grid.Rows)
            {
                var it = new BigItem();
                it.R = (Rec)row.Tag;
                it.Delete = true.Equals(row.Cells[3].Value);
                it.Move = true.Equals(row.Cells[4].Value);
                it.Target = Convert.ToString(row.Cells[5].Value).Trim().Trim('"');
                it.KeepPath = true.Equals(row.Cells[6].Value);
                if (!it.Delete && !it.Move) continue;
                if (it.Move)
                {
                    PathCheck pc = PathCheck.Validate(it.Target);
                    bool rooted = it.Target.StartsWith(@"\\") || (it.Target.Length >= 3 && it.Target[1] == ':' && it.Target[2] == '\\');
                    if (it.Target.Length == 0 || !rooted)
                    {
                        UiUtil.Box(this, L.F("Für „{0}“ fehlt ein vollständiger Zielordner (z. B. E:\\Auslagerung oder \\\\NAS\\Archiv).", it.R.Name), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    if (pc.Path != null && !pc.CanModify)
                    {
                        UiUtil.Box(this, L.F("Der Zielordner „{0}“ ist nicht beschreibbar.", it.Target), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                }
                list.Add(it);
            }
            if (list.Count == 0) { UiUtil.Box(this, "Es ist keine Datei zum Löschen oder Verschieben markiert.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            int del = list.Count(x => x.Delete), mov = list.Count(x => x.Move);
            if (UiUtil.Box(this, L.F("{0} Datei(en) löschen und {1} Datei(en) verschieben?", del, mov), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Items = list;
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>Inhaltlich gleiche Dateien: je Gruppe festlegen, welche Datei bleibt; die übrigen werden entfernt.</summary>
    public class DupForm : Form
    {
        readonly DataGridView grid;
        readonly ComboBox cbRule = new ComboBox();
        readonly Label lblCount = UiUtil.Lbl("");
        readonly List<DupGroup> groups;
        bool guard;
        /// <summary>Dateien, die entfernt werden sollen (nicht angehakt).</summary>
        public List<FileItem> Remove = new List<FileItem>();

        public DupForm(List<DupGroup> groups, bool permanent)
        {
            this.groups = groups;
            Text = L.T("Inhaltlich gleiche Dateien");
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1250, 700);
            MinimizeBox = false; ShowInTaskbar = false;

            var layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill; layout.ColumnCount = 1; layout.RowCount = 4; layout.Padding = new Padding(8);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var lh = new Label();
            lh.AutoSize = true; lh.MaximumSize = new Size(1200, 0); lh.Margin = new Padding(3, 0, 3, 6);
            lh.Text = L.T("Jede Gruppe enthält Dateien mit exakt gleichem Inhalt (SHA-256). Angehakt = bleibt erhalten. Je Gruppe muss mindestens eine Datei angehakt sein.") + " " +
                (permanent ? L.T("Nicht angehakte Dateien werden ENDGÜLTIG gelöscht (Quarantäne ist ausgeschaltet).") : L.T("Nicht angehakte Dateien kommen in den Quarantäne-Ordner und lassen sich über „Rückgängig…“ wiederherstellen."));
            layout.Controls.Add(lh, 0, 0);

            var bar = UiUtil.Flow();
            var tip = UiUtil.Tip();
            cbRule.DropDownStyle = ComboBoxStyle.DropDownList; cbRule.Width = 260;
            foreach (string s in new[] { "Älteste Datei behalten", "Neueste Datei behalten", "Kürzesten Pfad behalten", "Erste in der Ordnerreihenfolge behalten" }) cbRule.Items.Add(L.T(s));
            cbRule.SelectedIndex = 0;
            bar.Controls.Add(UiUtil.Pair("Regel:", cbRule, tip, "Legt für alle Gruppen fest, welche Datei angehakt wird (erhalten bleibt). Danach lassen sich einzelne Häkchen von Hand ändern."));
            var bApply = UiUtil.Btn("Auf alle Gruppen anwenden", delegate { ApplyRule(); });
            UiUtil.Hint(tip, bApply, "Setzt die Häkchen in allen Gruppen nach der gewählten Regel neu. Ausgeführt wird erst mit „Nicht angehakte entfernen“.");
            bar.Controls.Add(bApply);
            var bKeep = UiUtil.Btn("Alle behalten", delegate { SetAll(true); });
            UiUtil.Hint(tip, bKeep, "Hakt alle Dateien an – dann wird nichts entfernt. Praktisch, um nur einzelne Gruppen zu bearbeiten.");
            bar.Controls.Add(bKeep);
            UiUtil.Hint(tip, lblCount, "So viele Dateien würden entfernt und so viel Speicherplatz würde frei.");
            bar.Controls.Add(lblCount);
            layout.Controls.Add(bar, 0, 1);

            grid = UiUtil.Grid(false);
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.Columns.Add(UiUtil.Col("Gruppe", 60, true));
            grid.Columns.Add(UiUtil.Chk("Behalten", 70));
            grid.Columns.Add(UiUtil.Col("Name", 280, true));
            grid.Columns.Add(UiUtil.Col("Größe", 80, true));
            grid.Columns.Add(UiUtil.Col("Geändert", 125, true));
            grid.Columns.Add(UiUtil.Col("Ordner", 560, true));
            grid.Columns[0].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            grid.Columns[3].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            Color shade = Color.FromArgb(240, 244, 250);
            foreach (DupGroup g in groups)
                foreach (FileItem f in g.Files)
                {
                    int i = grid.Rows.Add(g.No.ToString("N0"), false, f.Name, Fmt.Size(f.Size), DateTime.FromFileTime(f.WriteTime).ToString("g"), f.Dir);
                    grid.Rows[i].Tag = new object[] { g, f };
                    if (g.No % 2 == 0) grid.Rows[i].DefaultCellStyle.BackColor = shade;
                }
            grid.CurrentCellDirtyStateChanged += delegate
            {
                if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            grid.CellValueChanged += delegate (object s, DataGridViewCellEventArgs e) { if (!guard && e.RowIndex >= 0 && e.ColumnIndex == 1) UpdateCount(); };
            grid.CellDoubleClick += delegate (object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex >= 0 && e.ColumnIndex != 1) UiUtil.ShowInExplorer(((FileItem)((object[])grid.Rows[e.RowIndex].Tag)[1]).Path);
            };
            grid.Columns[1].ToolTipText = L.T("Häkchen = diese Datei bleibt erhalten");
            grid.Columns[5].ToolTipText = L.T("Doppelklick auf eine Zeile zeigt die Datei im Explorer");
            layout.Controls.Add(grid, 0, 2);

            var bottom = new FlowLayoutPanel();
            bottom.FlowDirection = FlowDirection.RightToLeft; bottom.AutoSize = true; bottom.Dock = DockStyle.Fill;
            var cancel = UiUtil.Btn("Schließen", null); cancel.DialogResult = DialogResult.Cancel;
            var ok = UiUtil.Btn("Nicht angehakte entfernen", delegate { Collect(); });
            ok.Font = new Font(Font, FontStyle.Bold);
            UiUtil.Hint(tip, ok, permanent ? "Löscht alle nicht angehakten Dateien endgültig." : "Verschiebt alle nicht angehakten Dateien in den Quarantäne-Ordner.");
            UiUtil.Hint(tip, cancel, "Schließt das Fenster, ohne etwas zu ändern. Die Liste der Duplikate bleibt in der Ergebnisdatei erhalten.");
            bottom.Controls.Add(cancel); bottom.Controls.Add(ok);
            layout.Controls.Add(bottom, 0, 3);
            Controls.Add(layout);
            CancelButton = cancel;
            ApplyRule();
        }

        IEnumerable<DataGridViewRow> RowsOf(DupGroup g)
        {
            foreach (DataGridViewRow r in grid.Rows) if (((object[])r.Tag)[0] == g) yield return r;
        }

        void ApplyRule()
        {
            grid.EndEdit();
            guard = true;
            foreach (DupGroup g in groups)
            {
                FileItem keep;
                switch (cbRule.SelectedIndex)
                {
                    case 1: keep = g.Files.OrderByDescending(f => f.WriteTime).First(); break;
                    case 2: keep = g.Files.OrderBy(f => f.Path.Length).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).First(); break;
                    case 3: keep = g.Files.First(); break;
                    default: keep = g.Files.OrderBy(f => f.WriteTime).First(); break;
                }
                foreach (DataGridViewRow r in RowsOf(g)) r.Cells[1].Value = ((object[])r.Tag)[1] == keep;
            }
            guard = false;
            UpdateCount();
        }

        void SetAll(bool on)
        {
            grid.EndEdit();
            guard = true;
            foreach (DataGridViewRow r in grid.Rows) r.Cells[1].Value = on;
            guard = false;
            UpdateCount();
        }

        void UpdateCount()
        {
            int n = 0; long b = 0;
            foreach (DataGridViewRow r in grid.Rows)
                if (!true.Equals(r.Cells[1].Value)) { n++; b += ((FileItem)((object[])r.Tag)[1]).Size; }
            lblCount.Text = L.F("{0} Gruppen · {1} Dateien zum Entfernen · {2} werden frei", groups.Count.ToString("N0"), n.ToString("N0"), Fmt.Size(b));
        }

        void Collect()
        {
            grid.EndEdit();
            var list = new List<FileItem>();
            foreach (DupGroup g in groups)
            {
                var rows = RowsOf(g).ToList();
                if (!rows.Any(r => true.Equals(r.Cells[1].Value)))
                {
                    UiUtil.Box(this, L.F("In Gruppe {0} ist keine Datei angehakt. Je Gruppe muss mindestens eine Datei erhalten bleiben.", g.No), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    grid.ClearSelection(); rows[0].Selected = true; grid.FirstDisplayedScrollingRowIndex = rows[0].Index;
                    return;
                }
                foreach (DataGridViewRow r in rows) if (!true.Equals(r.Cells[1].Value)) list.Add((FileItem)((object[])r.Tag)[1]);
            }
            if (list.Count == 0) { UiUtil.Box(this, "Alle Dateien sind angehakt – es gibt nichts zu entfernen.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            Remove = list;
            DialogResult = DialogResult.OK;
        }
    }
}