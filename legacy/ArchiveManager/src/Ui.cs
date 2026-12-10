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

        public static DataGridView Grid(bool virtualMode) { return Grid(new DataGridView(), virtualMode); }

        public static DataGridView Grid(DataGridView g, bool virtualMode)
        {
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

        /// <summary>
        /// Führt eine längere Arbeit im Hintergrund aus und wartet darauf, ohne dass das Fenster einfriert („Keine Rückmeldung“):
        /// das Fenster ist so lange gesperrt und zeigt den Wartecursor. Die Arbeit darf keine Steuerelemente anfassen.
        /// </summary>
        public static T Pumped<T>(Form f, Func<T> work)
        {
            bool was = f.Enabled;
            f.UseWaitCursor = true;
            f.Enabled = false;
            try
            {
                System.Threading.Tasks.Task<T> t = System.Threading.Tasks.Task.Run(work);
                while (!t.IsCompleted) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
                return t.GetAwaiter().GetResult();
            }
            finally { f.Enabled = was; f.UseWaitCursor = false; }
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

    /// <summary>
    /// Auswahlfeld mit Mehrfachauswahl: sieht aus wie ein Dropdown, klappt eine Liste mit Häkchen auf.
    /// Keine Auswahl bedeutet „(alle)“. Schlüssel sind die deutschen Texte, angezeigt wird die Übersetzung.
    /// </summary>
    public sealed class MultiPick : Control
    {
        sealed class Item
        {
            public readonly string Key, Text;
            public Item(string key) { Key = key; Text = key == null ? L.T("(alle)") : L.T(key); }
            public override string ToString() { return Text; }
        }

        readonly List<Item> items = new List<Item>();
        readonly HashSet<string> sel = new HashSet<string>(StringComparer.Ordinal);
        ToolStripDropDown drop;
        Font bold;
        bool hot;
        public int DropDownWidth;
        /// <summary>Ausgelöst, wenn sich die Auswahl durch den Benutzer ändert.</summary>
        public event EventHandler SelectionChanged;

        public MultiPick()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Height = PreferredHeight;
        }

        int PreferredHeight { get { return Font.Height + 10; } }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Height = PreferredHeight; }
        protected override Size DefaultSize { get { return new Size(150, 23); } }

        /// <summary>Gewählte Schlüssel; leer = alle.</summary>
        public HashSet<string> Selected { get { return new HashSet<string>(sel, StringComparer.Ordinal); } }

        public void SetItems(IEnumerable<string> keys)
        {
            items.Clear();
            foreach (Item it in keys.Select(k => new Item(k)).OrderBy(i => i.Text, StringComparer.CurrentCultureIgnoreCase)) items.Add(it);
            sel.RemoveWhere(k => !items.Any(i => i.Key == k));
            UpdateText();
        }

        /// <summary>Setzt die Auswahl ohne SelectionChanged; null oder leer = alle. Unbekannte Schlüssel werden ignoriert.</summary>
        public void SetSelected(IEnumerable<string> keys)
        {
            sel.Clear();
            if (keys != null) foreach (string k in keys) if (k != null && items.Any(i => i.Key == k)) sel.Add(k);
            if (sel.Count == items.Count && items.Count > 1) sel.Clear();
            UpdateText();
        }

        public bool Matches(string key) { return sel.Count == 0 || sel.Contains(key); }

        void UpdateText()
        {
            if (sel.Count == 0) Text = L.T("(alle)");
            else if (sel.Count == 1) Text = items.First(i => sel.Contains(i.Key)).Text;
            else
            {
                string joined = string.Join(", ", items.Where(i => sel.Contains(i.Key)).Select(i => i.Text));
                Text = TextRenderer.MeasureText(joined, Font).Width <= Width - 26 ? joined : L.F("{0} ausgewählt", sel.Count);
            }
            Invalidate();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); UpdateText(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var r = ClientRectangle;
            var state = !Enabled ? System.Windows.Forms.VisualStyles.ComboBoxState.Disabled
                : hot || (drop != null && drop.Visible) ? System.Windows.Forms.VisualStyles.ComboBoxState.Hot
                : System.Windows.Forms.VisualStyles.ComboBoxState.Normal;
            int bw = SystemInformation.VerticalScrollBarWidth;
            if (ComboBoxRenderer.IsSupported)
            {
                ComboBoxRenderer.DrawTextBox(e.Graphics, r, state);
                ComboBoxRenderer.DrawDropDownButton(e.Graphics, new Rectangle(r.Right - bw - 1, r.Top + 1, bw, r.Height - 2), state);
            }
            else
            {
                e.Graphics.FillRectangle(SystemBrushes.Window, r);
                ControlPaint.DrawBorder3D(e.Graphics, r, Border3DStyle.Sunken);
                ControlPaint.DrawComboButton(e.Graphics, new Rectangle(r.Right - bw - 2, r.Top + 2, bw, r.Height - 4), ButtonState.Normal);
            }
            var tr = new Rectangle(r.Left + 4, r.Top, r.Width - bw - 8, r.Height);
            Color fc = !Enabled ? SystemColors.GrayText : sel.Count > 0 ? Color.FromArgb(0, 70, 140) : ForeColor;
            if (bold == null || bold.Size != Font.Size) bold = new Font(Font, FontStyle.Bold);
            TextRenderer.DrawText(e.Graphics, Text, sel.Count > 0 ? bold : Font, tr, fc,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, new Rectangle(r.Left + 2, r.Top + 3, r.Width - bw - 5, r.Height - 6));
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            if (drop != null && drop.Visible) drop.Close(); else Open();
        }

        protected override bool IsInputKey(Keys k) { return k == Keys.Down || k == Keys.Space || k == Keys.F4 || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.F4 || e.KeyCode == Keys.Space || (e.KeyCode == Keys.Down && e.Alt) || e.KeyCode == Keys.Down) { e.Handled = true; Open(); }
        }

        public void ShowList() { Open(); }

        void Open()
        {
            if (!Enabled || items.Count == 0) return;
            var list = new CheckedListBox();
            list.CheckOnClick = true; list.BorderStyle = BorderStyle.None; list.IntegralHeight = false; list.Font = Font;
            list.Items.Add(new Item(null), sel.Count == 0);
            foreach (Item it in items) list.Items.Add(it, sel.Contains(it.Key));
            int rows = Math.Min(list.Items.Count, 20);
            int w = Math.Max(Width, DropDownWidth);
            foreach (Item it in items) w = Math.Max(w, TextRenderer.MeasureText(it.Text, Font).Width + 40);
            list.Size = new Size(Math.Min(w, 600), rows * list.ItemHeight + 4);
            bool busy = false;
            list.ItemCheck += delegate (object s, ItemCheckEventArgs e)
            {
                if (busy) return;
                busy = true;
                BeginInvoke((Action)delegate
                {
                    if (e.Index == 0)
                    {
                        // „(alle)“ angeklickt: alle Häkchen weg, „(alle)“ bleibt gesetzt
                        for (int i = 1; i < list.Items.Count; i++) list.SetItemChecked(i, false);
                        list.SetItemChecked(0, true);
                        sel.Clear();
                    }
                    else
                    {
                        sel.Clear();
                        for (int i = 1; i < list.Items.Count; i++) if (list.GetItemChecked(i)) sel.Add(((Item)list.Items[i]).Key);
                        if (sel.Count == 0) for (int i = 1; i < list.Items.Count; i++) list.SetItemChecked(i, false);
                        list.SetItemChecked(0, sel.Count == 0);
                    }
                    busy = false;
                    UpdateText();
                    if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
                });
            };
            var host = new ToolStripControlHost(list);
            host.Margin = Padding.Empty; host.Padding = Padding.Empty; host.AutoSize = false; host.Size = list.Size;
            drop = new ToolStripDropDown();
            drop.Padding = new Padding(1); drop.AutoClose = true; drop.Items.Add(host);
            drop.Closed += delegate { Invalidate(); };
            drop.Show(this, new Point(0, Height));
            list.Focus();
        }
    }

    /// <summary>
    /// SplitContainer, der beim Verkleinern nie wirft. Der eingebaute wirft in seinem eigenen OnResize „Die SplitterDistance
    /// muss zwischen Panel1MinSize und Width - Panel2MinSize liegen“, sobald er kleiner wird als beide Mindestgrößen plus
    /// Trennlinie – etwa beim Minimieren, beim Verkleinern des Fensters oder nach einem DPI-Wechsel (Fehler aus 1.8.0 im
    /// Bereich „Sichern“). Hier sind die Mindestgrößen weich (MinSize1, MinSize2): Reicht der Platz nicht, gelten vorübergehend
    /// 0; ist er wieder da, gelten sie wieder. SetDistance setzt die Trennlinie ohne Ausnahme.
    /// </summary>
    public class SafeSplit : SplitContainer
    {
        int min1 = 25, min2 = 25;   // wie die Vorgabe des SplitContainer: kein Bereich klappt ganz zu, solange Platz ist

        /// <summary>Gewünschte Mindestgröße des oberen bzw. linken Bereichs (nur, solange der Platz reicht).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int MinSize1 { get { return min1; } set { min1 = Math.Max(0, value); ApplyMins(); } }

        /// <summary>Gewünschte Mindestgröße des unteren bzw. rechten Bereichs (nur, solange der Platz reicht).</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int MinSize2 { get { return min2; } set { min2 = Math.Max(0, value); ApplyMins(); } }

        int Extent { get { return Orientation == Orientation.Horizontal ? Height : Width; } }

        void ApplyMins() { ApplyMins(Extent); }

        // extent: Höhe (waagerecht) bzw. Breite, für die die Mindestgrößen gelten sollen
        void ApplyMins(int extent)
        {
            bool fits = extent - SplitterWidth >= min1 + min2;
            int want1 = fits ? min1 : 0, want2 = fits ? min2 : 0;
            try
            {
                // erst verkleinern, dann vergrößern – so ist jeder Zwischenstand zulässig
                if (Panel1MinSize > want1) Panel1MinSize = want1;
                if (Panel2MinSize > want2) Panel2MinSize = want2;
                if (Panel1MinSize < want1) Panel1MinSize = want1;
                if (Panel2MinSize < want2) Panel2MinSize = want2;
            }
            catch (InvalidOperationException) { }
            catch (ArgumentException) { }
        }

        // Vor dem Verkleinern die Mindestgrößen senken (der eingebaute SplitContainer passt die Trennlinie schon beim Setzen
        // der Größe an und wirft dort); nach dem Vergrößern (OnResize) wieder anheben.
        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            ApplyMins(Orientation == Orientation.Horizontal ? height : width);
            try { base.SetBoundsCore(x, y, width, height, specified); }
            catch (InvalidOperationException) { }   // Sicherheitsnetz: zu klein, beim nächsten Vergrößern wieder richtig
            catch (ArgumentException) { }
        }

        protected override void OnResize(EventArgs e)
        {
            ApplyMins();
            try { base.OnResize(e); }
            catch (InvalidOperationException) { }
            catch (ArgumentException) { }
        }

        /// <summary>Trennlinie auf distance setzen, in den zulässigen Bereich geklemmt; false, wenn es gerade nicht geht.</summary>
        public bool SetDistance(int distance)
        {
            int max = Extent - SplitterWidth - Panel2MinSize;
            if (max < Panel1MinSize) return false;
            try { SplitterDistance = Math.Max(Panel1MinSize, Math.Min(max, distance)); return true; }
            catch (InvalidOperationException) { return false; }
            catch (ArgumentException) { return false; }
        }
    }

    /// <summary>
    /// Tabelle mit einer Kästchenspalte, die die Zeilenauswahl zeigt und ändert (wie die Kontrollkästchen im Explorer):
    /// ein Klick ins Kästchen wählt die Zeile zusätzlich aus oder ab, ohne die übrige Auswahl aufzuheben;
    /// das Kästchen in der Überschrift wählt alle angezeigten Zeilen aus oder ab.
    /// </summary>
    public sealed class CheckGrid : DataGridView
    {
        /// <summary>Spalte mit den Kästchen; -1 = keine.</summary>
        public int CheckColumn = -1;
        /// <summary>Klick ins Kästchen einer Zeile (Zeilennummer) oder der Überschrift (-1).</summary>
        public event Action<int, Keys> CheckClicked;

        protected override void WndProc(ref Message m)
        {
            if ((m.Msg == 0x0201 || m.Msg == 0x0203) && CheckColumn >= 0)   // WM_LBUTTONDOWN, WM_LBUTTONDBLCLK
            {
                long lp = m.LParam.ToInt64();
                HitTestInfo h = HitTest((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                if (h.ColumnIndex == CheckColumn && (h.Type == DataGridViewHitTestType.Cell || h.Type == DataGridViewHitTestType.ColumnHeader))
                {
                    // die übliche Zeilenauswahl per Klick übergehen
                    if (!Focused) Focus();
                    long wp = m.WParam.ToInt64();
                    Keys mods = ((wp & 0x4) != 0 ? Keys.Shift : Keys.None) | ((wp & 0x8) != 0 ? Keys.Control : Keys.None);   // MK_SHIFT, MK_CONTROL
                    if (CheckClicked != null) CheckClicked(h.Type == DataGridViewHitTestType.ColumnHeader ? -1 : h.RowIndex, mods);
                    return;
                }
            }
            base.WndProc(ref m);
        }

        public int SelectedCount { get { return Rows.GetRowCount(DataGridViewElementStates.Selected); } }

        public bool IsRowSelected(int i) { return i >= 0 && i < RowCount && (Rows.GetRowState(i) & DataGridViewElementStates.Selected) != 0; }
    }

    /// <summary>Filterbare, sortierbare Tabelle für Befunde und Ergebnisse.</summary>
    public class RecView : UserControl
    {
        List<Rec> data = new List<Rec>();
        List<Rec> view = new List<Rec>();
        readonly MultiPick cbCat = new MultiPick(), cbProb = new MultiPick(), cbTyp = new MultiPick();
        readonly TextBox txt = new TextBox();
        readonly Label lblCount = UiUtil.Lbl("");
        readonly CheckGrid grid = new CheckGrid();
        int chkCol, lastCheck = -1, menuRow = -1;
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
            foreach (MultiPick c in new[] { cbCat, cbProb, cbTyp }) { c.Margin = new Padding(3, 3, 3, 3); c.SelectionChanged += delegate { if (!loading) Apply(); }; }
            cbCat.Width = 170; cbProb.Width = 240; cbTyp.Width = 110; txt.Width = 240;
            cbProb.DropDownWidth = 320;
            var tip = UiUtil.Tip();
            bar.Controls.Add(UiUtil.Pair("Kategorie:", cbCat, tip, "Zeigt nur Befunde der angehakten Kategorien: Datenmüll, Namensproblem, Struktur oder Hinweis. Mehrere Häkchen sind möglich; „(alle)“ hebt den Filter auf."));
            bar.Controls.Add(UiUtil.Pair("Problem:", cbProb, tip, "Zeigt nur Befunde mit den angehakten Problemen, z. B. „Überlanger Dateiname“ und „Überlanger Pfad“. Mehrere Häkchen sind möglich; „(alle)“ hebt den Filter auf."));
            bar.Controls.Add(UiUtil.Pair("Dateityp:", cbTyp, tip, "Zeigt nur Befunde mit den angehakten Dateiendungen. Mehrere Häkchen sind möglich; „(alle)“ hebt den Filter auf."));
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
            UiUtil.Grid(grid, true);
            grid.ReadOnly = true;
            string[] heads = { "Kategorie", "Problem", "Name", "Typ", "Größe", "Ordner", "Detail", "Status", "Neuer Pfad" };
            int[] widths = { 120, 190, 260, 70, 80, 330, 300, 200, 300 };
            for (int i = 0; i < heads.Length; i++) grid.Columns.Add(UiUtil.Col(heads[i], widths[i], true));
            grid.Columns[4].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            // Auswahlkästchen direkt vor „Name“
            var chk = new DataGridViewCheckBoxColumn();
            chk.HeaderText = ""; chk.Width = 30; chk.ReadOnly = true; chk.Resizable = DataGridViewTriState.False; chk.SortMode = DataGridViewColumnSortMode.NotSortable;
            chk.ToolTipText = L.T("Auswahl: Ein Klick ins Kästchen wählt die Zeile aus oder ab, ohne die übrige Auswahl aufzuheben (mit Umschalt: alle Zeilen bis dahin). Das Kästchen in der Überschrift wählt alle angezeigten Zeilen aus oder ab. Die Befehle der rechten Maustaste gelten für die ausgewählten Zeilen.");
            chkCol = grid.Columns.Add(chk);
            chk.DisplayIndex = 2;
            grid.CheckColumn = chkCol;
            grid.CheckClicked += OnCheckClicked;
            grid.CellValueNeeded += delegate (object s, DataGridViewCellValueEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= view.Count) return;
                e.Value = e.ColumnIndex == chkCol ? (object)grid.IsRowSelected(e.RowIndex) : getters[e.ColumnIndex](view[e.RowIndex]);
            };
            grid.CellPainting += delegate (object s, DataGridViewCellPaintingEventArgs e)
            {
                if (e.RowIndex != -1 || e.ColumnIndex != chkCol) return;
                // Kästchen in der Überschrift: alle / einige / keine der angezeigten Zeilen ausgewählt
                e.PaintBackground(e.CellBounds, false);
                int n = grid.SelectedCount;
                var st = n == 0 || grid.RowCount == 0 ? System.Windows.Forms.VisualStyles.CheckBoxState.UncheckedNormal
                    : n >= grid.RowCount ? System.Windows.Forms.VisualStyles.CheckBoxState.CheckedNormal
                    : System.Windows.Forms.VisualStyles.CheckBoxState.MixedNormal;
                Size cs = CheckBoxRenderer.GetGlyphSize(e.Graphics, st);
                CheckBoxRenderer.DrawCheckBox(e.Graphics, new Point(e.CellBounds.Left + (e.CellBounds.Width - cs.Width) / 2, e.CellBounds.Top + (e.CellBounds.Height - cs.Height) / 2), st);
                e.Handled = true;
            };
            grid.SelectionChanged += delegate { grid.InvalidateCell(chkCol, -1); UpdateCount(); };
            grid.ColumnHeaderMouseClick += delegate (object s, DataGridViewCellMouseEventArgs e)
            {
                if (e.ColumnIndex == chkCol) return;
                if (sortCol == e.ColumnIndex) sortAsc = !sortAsc; else { sortCol = e.ColumnIndex; sortAsc = true; }
                Apply();
            };
            var menu = new ContextMenuStrip();
            menu.Items.Add(L.T("Im Explorer anzeigen"), null, delegate { Rec r = MenuRec(); if (r != null) UiUtil.ShowInExplorer(r.FullPath); });
            ToolStripItem miCopy = menu.Items.Add(L.T("Pfad kopieren"), null, delegate
            {
                var sel = Selected();
                if (sel.Count == 0) { Rec r = MenuRec(); if (r != null) sel.Add(r); }
                if (sel.Count > 0) try { Clipboard.SetText(string.Join("\r\n", sel.Select(r => r.FullPath))); } catch (Exception) { }
            });
            menu.Items.Add(new ToolStripSeparator());
            ToolStripItem miAll = menu.Items.Add(L.T("Alle angezeigten auswählen"), null, delegate { grid.SelectAll(); });
            ((ToolStripMenuItem)miAll).ShortcutKeyDisplayString = L.T("Strg+A");
            ToolStripItem miNone = menu.Items.Add(L.T("Auswahl aufheben"), null, delegate { grid.ClearSelection(); });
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
                int c = grid.SelectedCount;
                miCopy.Text = c > 1 ? L.F("Pfade kopieren ({0} Einträge)", c.ToString("N0")) : L.T("Pfad kopieren");
                miAll.Enabled = grid.RowCount > 0 && c < grid.RowCount;
                miNone.Enabled = c > 0;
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
                if (e.Button != MouseButtons.Right) return;
                menuRow = e.RowIndex;
                if (e.RowIndex >= 0 && !grid.IsRowSelected(e.RowIndex))
                    grid.CurrentCell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex >= 0 && e.ColumnIndex != chkCol ? e.ColumnIndex : 0];
            };
            grid.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Delete) { e.Handled = true; FireDelete(e.Shift); }
                else if (e.KeyCode == Keys.Space && !e.Control && !e.Alt && grid.CurrentCell != null)
                {
                    // Leertaste: aktuelle Zeile aus- oder abwählen, die übrige Auswahl bleibt
                    e.Handled = true;
                    OnCheckClicked(grid.CurrentCell.RowIndex, e.Shift ? Keys.Shift : Keys.None);
                }
            };
            menu.Closed += delegate { BeginInvoke((Action)delegate { menuRow = -1; }); };

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(grid, 0, 1);
            Controls.Add(layout);
        }

        /// <summary>Die Zeile, auf die rechts geklickt wurde; sonst die aktuelle Zeile.</summary>
        Rec MenuRec()
        {
            int i = menuRow >= 0 ? menuRow : grid.CurrentCell != null ? grid.CurrentCell.RowIndex : -1;
            return i >= 0 && i < view.Count ? view[i] : null;
        }

        /// <summary>Kästchen angeklickt: Zeile aus- oder abwählen (mit Umschalt den Bereich bis zum letzten Klick), Überschrift: alle angezeigten.</summary>
        void OnCheckClicked(int row, Keys mods)
        {
            if (grid.RowCount == 0) return;
            if (row < 0)
            {
                if (grid.SelectedCount >= grid.RowCount) grid.ClearSelection(); else grid.SelectAll();
                lastCheck = -1;
                return;
            }
            if (row >= grid.RowCount) return;
            bool on = !grid.IsRowSelected(row);
            if ((mods & Keys.Shift) != 0 && lastCheck >= 0 && lastCheck < grid.RowCount)
            {
                on = grid.IsRowSelected(lastCheck);
                for (int i = Math.Min(lastCheck, row); i <= Math.Max(lastCheck, row); i++) grid.Rows[i].Selected = on;
            }
            else grid.Rows[row].Selected = on;
            lastCheck = row;
        }

        void UpdateCount()
        {
            string s = view.Count == data.Count ? L.F("{0} Einträge", view.Count.ToString("N0")) : L.F("{0} von {1} Einträgen", view.Count.ToString("N0"), data.Count.ToString("N0"));
            int n = grid.SelectedCount;
            if (n > 1) s += " · " + L.F("{0} ausgewählt", n.ToString("N0"));
            lblCount.Text = s;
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
            HashSet<string> cat = cbCat.Selected, prob = cbProb.Selected, typ = cbTyp.Selected;
            string q = txt.Text; int sc = sortCol; bool sa = sortAsc;
            data = recs ?? new List<Rec>();
            loading = true;
            // gewählte Werte bleiben wählbar, auch wenn sie gerade keine Einträge haben (z. B. nach dem Lockern eines Grenzwerts)
            cbCat.SetItems(data.Select(r => r.Cat).Concat(cat).Distinct());
            cbProb.SetItems(data.Select(r => r.Problem).Concat(prob).Distinct());
            cbTyp.SetItems(data.Select(r => r.Typ).Concat(typ).Distinct());
            cbCat.SetSelected(cat); cbProb.SetSelected(prob); cbTyp.SetSelected(typ);
            txt.Text = q;
            timer.Stop();
            sortCol = sc; sortAsc = sa;
            loading = false;
            Apply();
        }

        void FillAll()
        {
            cbCat.SetItems(data.Select(r => r.Cat).Distinct());
            cbProb.SetItems(data.Select(r => r.Problem).Distinct());
            cbTyp.SetItems(data.Select(r => r.Typ).Distinct());
        }

        public void SetData(List<Rec> recs)
        {
            data = recs ?? new List<Rec>();
            loading = true;
            FillAll();
            cbCat.SetSelected(null); cbProb.SetSelected(null); cbTyp.SetSelected(null);
            txt.Text = "";
            timer.Stop();
            sortCol = -1;
            loading = false;
            Apply();
        }

        public void ResetFilter()
        {
            loading = true;
            cbCat.SetSelected(null); cbProb.SetSelected(null); cbTyp.SetSelected(null); txt.Text = "";
            timer.Stop();
            loading = false;
            Apply();
        }

        /// <summary>Nur für den Bildschirmfoto-Testmodus: zwei Probleme anhaken und die Liste aufklappen.</summary>
        public void TestMultiFilter()
        {
            var keys = data.Select(r => r.Problem).Distinct().OrderBy(x => L.T(x), StringComparer.CurrentCultureIgnoreCase).Take(2).ToList();
            loading = true; cbProb.SetSelected(keys); loading = false;
            Apply();
            cbProb.ShowList();
        }

        /// <summary>Filtert auf genau eine Kategorie bzw. ein Problem (null = alle), z. B. beim Klick in die Übersicht.</summary>
        public void SetFilter(string cat, string problem)
        {
            loading = true;
            cbCat.SetSelected(cat == null ? null : new[] { cat });
            cbProb.SetSelected(problem == null ? null : new[] { problem });
            loading = false;
            Apply();
        }

        void Apply()
        {
            string q = txt.Text.Trim();
            var v = new List<Rec>();
            foreach (Rec r in data)
            {
                if (!cbCat.Matches(r.Cat)) continue;
                if (!cbProb.Matches(r.Problem)) continue;
                if (!cbTyp.Matches(r.Typ)) continue;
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
            grid.ClearSelection();   // nichts vorausgewählt: die Kästchen zeigen nur, was bewusst gewählt wurde
            grid.Invalidate();
            lastCheck = -1;
            UpdateCount();
        }

        /// <summary>Nur für den Bildschirmfoto-Testmodus: Kästchen anklicken wie mit der Maus (Zeilen bzw. -1 = Überschrift).</summary>
        public void TestCheck(params int[] rows)
        {
            foreach (int r in rows) OnCheckClicked(r, Keys.None);
        }

        /// <summary>Nur für Tests: Klick ins Kästchen der Zeile row als echte Mausnachricht an die Tabelle schicken.</summary>
        public void TestClickBox(int row, bool shift)
        {
            Rectangle r = row < 0 ? grid.GetCellDisplayRectangle(chkCol, -1, false) : grid.GetCellDisplayRectangle(chkCol, row, false);
            IntPtr lp = (IntPtr)(((r.Top + r.Height / 2) << 16) | ((r.Left + r.Width / 2) & 0xFFFF));
            IntPtr wp = (IntPtr)(1 | (shift ? 4 : 0));   // MK_LBUTTON, MK_SHIFT
            SendMessage(grid.Handle, 0x0201, wp, lp);
            SendMessage(grid.Handle, 0x0202, IntPtr.Zero, lp);
        }

        /// <summary>Nur für Tests: Anzahl ausgewählter Zeilen.</summary>
        public int SelectedCount { get { return grid.SelectedCount; } }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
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
        readonly DataGridViewTextBoxColumn colOrigin;
        readonly Button btnAbbr;
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        Func<List<Proposal>> replan;
        /// <summary>Vorbelegung für „Ausprobieren“ im Fenster „Abkürzungen“.</summary>
        public int MaxName = 50;
        /// <summary>Optional: Hinweistext neu bilden, wenn sich die Vorschläge durch eine Neuberechnung geändert haben.</summary>
        public Func<string> HintText;
        readonly Label lblHint = new Label();

        /// <summary>
        /// Neue Planung mit der aktuellen Abkürzungsliste (ohne neuen KI-Abruf). null = kein Menüpunkt „Abkürzung anlegen…“ und kein Knopf „Abkürzungen…“
        /// (z. B. bei „Repariere Namen“ und Verweisen).
        /// </summary>
        [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Func<List<Proposal>> Replan
        {
            get { return replan; }
            set { replan = value; btnAbbr.Visible = value != null; grid.ContextMenuStrip = value != null ? menu : null; }
        }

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

            var lh = lblHint;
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
            // Abkürzungsliste: nur, wenn der Aufrufer eine Neuberechnung liefert (Replan)
            btnAbbr = UiUtil.Btn("Abkürzungen…", delegate { OpenAbbr(); });
            btnAbbr.Visible = false;
            UiUtil.Hint(tip, btnAbbr, "Öffnet die Abkürzungsliste. Nach dem Speichern werden alle Vorschläge neu berechnet; von Hand geänderte Namen und Häkchen bleiben. Claude wird dabei nicht erneut gefragt.");
            bar.Controls.Add(btnAbbr);
            UiUtil.Hint(tip, lblCount, "So viele Vorschläge sind zum Ausführen markiert.");
            bar.Controls.Add(lblCount);
            layout.Controls.Add(bar, 0, 1);

            grid = UiUtil.Grid(true);
            grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            grid.Columns.Add(UiUtil.Chk(heads[0], 70));
            grid.Columns.Add(UiUtil.Col(heads[1], pathMode ? 380 : 300, true));
            grid.Columns.Add(UiUtil.Col(heads[2], pathMode ? 380 : 300, false));
            // Rechtsklick auf einen Vorschlag: Abkürzung aus einem Wort des alten Namens anlegen
            ToolStripItem miAdd = menu.Items.Add(L.T("Abkürzung anlegen…"));
            miAdd.Click += delegate { AddAbbr(); };
            menu.Opening += delegate (object s, System.ComponentModel.CancelEventArgs e)
            {
                if (grid.CurrentCell == null || grid.CurrentCell.RowIndex < 0 || grid.CurrentCell.RowIndex >= view.Count) e.Cancel = true;
            };
            grid.CellMouseDown += delegate (object s, DataGridViewCellMouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && e.RowIndex < view.Count)
                {
                    grid.EndEdit();
                    grid.CurrentCell = grid[e.ColumnIndex >= 0 ? e.ColumnIndex : 1, e.RowIndex];
                }
            };
            // Herkunft des neuen Namens (KI, Regeln, abgeschnitten, von Hand) – nur, wenn die Vorschläge eine haben
            colOrigin = UiUtil.Col("Herkunft", 105, true);
            colOrigin.Visible = props.Any(x => x.Origin != Origin.None);
            grid.Columns.Add(colOrigin);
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
                    case 3: e.Value = p.OriginText(); break;
                    case 4: e.Value = (p.IsDir ? L.T("[Ordner]") + " " : "") + p.Reason; break;
                    case 5: e.Value = p.Dir; break;
                }
            };
            Font originBold = new Font(Font, FontStyle.Bold);
            grid.CellFormatting += delegate (object s, DataGridViewCellFormattingEventArgs e)
            {
                if (e.ColumnIndex != 3 || e.RowIndex < 0 || e.RowIndex >= view.Count) return;
                switch (view[e.RowIndex].Origin)
                {
                    case Origin.Ai: e.CellStyle.ForeColor = Color.FromArgb(110, 40, 170); e.CellStyle.Font = originBold; break;
                    case Origin.Cut: e.CellStyle.ForeColor = Color.FromArgb(190, 105, 0); e.CellStyle.Font = originBold; break;
                    case Origin.Manual: e.CellStyle.ForeColor = Color.FromArgb(0, 70, 140); break;
                    default: e.CellStyle.ForeColor = SystemColors.GrayText; break;
                }
            };
            grid.CellToolTipTextNeeded += delegate (object s, DataGridViewCellToolTipTextNeededEventArgs e)
            {
                if (e.ColumnIndex != 3 || e.RowIndex < 0 || e.RowIndex >= view.Count) return;
                e.ToolTipText = view[e.RowIndex].OriginDetail();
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
                        // bei möglicher Neuberechnung immer mitführen, sonst ginge ein von Hand eingetragener Name verloren
                        ApplyEdit(p, v, colOrigin.Visible || replan != null);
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
            grid.Columns[3].ToolTipText = L.T("Woher der neue Name stammt: KI = Vorschlag von Claude, Regeln = Abkürzungen, Datum, Füllwörter usw., Abgeschnitten = nach den Regeln noch zu lang und am Ende gekürzt, Von Hand = selbst geändert. Mauszeiger auf die Zelle zeigt die Einzelheiten.");
            grid.Columns[4].ToolTipText = L.T("Warum der Name geändert werden soll");
            bottom.Controls.Add(cancel); bottom.Controls.Add(ok);
            layout.Controls.Add(bottom, 0, 3);
            Controls.Add(layout);
            CancelButton = cancel;

            txt.TextChanged += delegate { timer.Stop(); timer.Start(); };
            timer.Interval = 300;
            timer.Tick += delegate { timer.Stop(); Apply(); };
            Apply();
        }

        /// <summary>Testmodus: neuen Namen in Zeile row so eintragen, als hätte der Benutzer die gelbe Zelle bearbeitet.</summary>
        internal void TestEdit(int row, string name)
        {
            grid.CurrentCell = grid[2, row];
            grid.BeginEdit(true);
            if (grid.EditingControl != null) grid.EditingControl.Text = name;
            grid.EndEdit();
        }

        /// <summary>
        /// Übernimmt einen von Hand eingetragenen Namen. track = Herkunft mitführen: der ursprüngliche Vorschlag wird gemerkt,
        /// wer ihn wieder einträgt, bekommt die alte Herkunft zurück; sonst gilt „Von Hand“.
        /// </summary>
        internal static void ApplyEdit(Proposal p, string v, bool track)
        {
            if (track && !string.Equals(v, p.NewName, StringComparison.Ordinal))
            {
                if (p.Origin != Origin.Manual)
                {
                    p.Suggested = string.Equals(p.NewName, p.OldName, StringComparison.Ordinal) ? null : p.NewName;
                    p.SuggestedOrigin = p.Origin;
                }
                p.Origin = p.Suggested != null && string.Equals(v, p.Suggested, StringComparison.Ordinal) ? p.SuggestedOrigin : Origin.Manual;
            }
            p.NewName = v;
            p.Checked = !string.Equals(p.NewName, p.OldName, StringComparison.Ordinal);
        }

        /// <summary>Testmodus: Filter „Pfad/Name enthält“ setzen.</summary>
        internal void TestFilter(string q)
        {
            txt.Text = q;
            timer.Stop();
            Apply();
        }

        /// <summary>Testmodus: Eintrag anlegen wie über „Abkürzung anlegen…“ (leere Kurzform = weglassen) und neu berechnen.</summary>
        internal void TestAddAbbr(string word, string shortForm)
        {
            bool persisted;
            if (AbbrAddForm.Add(word, shortForm, out persisted) == null) Recalc();
        }

        void AddAbbr()
        {
            grid.EndEdit();
            if (replan == null || grid.CurrentCell == null) return;
            int i = grid.CurrentCell.RowIndex;
            if (i < 0 || i >= view.Count) return;
            using (var f = new AbbrAddForm(view[i], all))
                if (f.ShowDialog(this) == DialogResult.OK) Recalc();
        }

        void OpenAbbr()
        {
            grid.EndEdit();
            using (var f = new AbbrForm(MaxName))
            {
                f.ShowDialog(this);
                if (f.Saved) Recalc();
            }
        }

        /// <summary>
        /// Alle Vorschläge mit der aktuellen Abkürzungsliste neu berechnen – auch die gerade ausgefilterten.
        /// Das Ergebnis kommt in dieselbe Liste, damit der Aufrufer genau diese Vorschläge ausführt.
        /// </summary>
        void Recalc()
        {
            if (replan == null) return;
            grid.EndEdit();
            string count = lblCount.Text;
            lblCount.Text = L.T("Berechne die Vorschläge neu …");
            List<Proposal> fresh;
            // im Hintergrund, damit das Fenster bei vielen Vorschlägen nicht einfriert
            try { fresh = UiUtil.Pumped(this, replan); }
            finally { lblCount.Text = count; }
            List<Proposal> merged = Merge(all, fresh);
            all.Clear();
            all.AddRange(merged);
            colOrigin.Visible = all.Any(x => x.Origin != Origin.None);
            if (HintText != null) lblHint.Text = HintText();
            Apply();
            grid.Invalidate();
        }

        /// <summary>
        /// Führt alte und neu berechnete Vorschläge zusammen (Schlüssel: Ordner + alter Name). Von Hand geänderte Zeilen bleiben, wie sie sind
        /// (auch wenn die neue Planung sie nicht mehr enthält); bei den übrigen gilt der neue Vorschlag mit dem bisherigen Häkchen.
        /// Ein Name, der unverändert bliebe, ist nie angehakt.
        /// </summary>
        internal static List<Proposal> Merge(List<Proposal> old, List<Proposal> fresh)
        {
            Func<Proposal, string> key = p => (p.Dir ?? "") + "\\" + p.OldName;
            Func<Proposal, bool> same = p => string.Equals(p.NewName, p.OldName, StringComparison.Ordinal);
            // ein Schlüssel kann mehrfach vorkommen (Pfad-Modus: Vorschlag und Warnzeile „nicht automatisch kürzbar“) –
            // dann gehört die n-te alte Zeile zur n-ten neuen
            var byKey = new Dictionary<string, Queue<Proposal>>(StringComparer.OrdinalIgnoreCase);
            foreach (Proposal f in fresh)
            {
                Queue<Proposal> q;
                if (!byKey.TryGetValue(key(f), out q)) byKey[key(f)] = q = new Queue<Proposal>();
                q.Enqueue(f);
            }
            var used = new HashSet<Proposal>();
            var result = new List<Proposal>();
            foreach (Proposal o in old)
            {
                Queue<Proposal> q;
                Proposal f = byKey.TryGetValue(key(o), out q) && q.Count > 0 ? q.Dequeue() : null;
                if (f == null)
                {
                    if (o.Origin == Origin.Manual) result.Add(o);
                    continue;
                }
                used.Add(f);
                if (o.Origin == Origin.Manual)
                {
                    // eigener Name bleibt; wer den Vorschlag wieder einträgt, bekommt den neuen samt Herkunft
                    o.Suggested = same(f) ? null : f.NewName;
                    o.SuggestedOrigin = f.Origin;
                    result.Add(o);
                    continue;
                }
                // war der Name vorher nicht kürzbar, hat niemand das Häkchen bewusst gesetzt oder entfernt
                f.Checked = !same(f) && (same(o) ? f.Checked : o.Checked);
                result.Add(f);
            }
            foreach (Proposal f in fresh)
            {
                if (!used.Add(f)) continue;
                if (same(f)) f.Checked = false;
                result.Add(f);
            }
            return result;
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