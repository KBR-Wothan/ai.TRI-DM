using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>
    /// Fenster „Abkürzungen“: Liste ansehen, suchen, anlegen, ändern, ein- und ausschalten, löschen, importieren,
    /// exportieren und ausprobieren. Gearbeitet wird auf einer Kopie; erst „Speichern“ schreibt in die ini.
    /// </summary>
    public class AbbrForm : Form
    {
        sealed class Row
        {
            public AbbrEntry E;
            public bool Omit;
            public string Kept = "";   // Kurzform vor dem Umschalten auf „weglassen“ – kommt beim Zurückschalten wieder
            public string Error;
        }

        readonly List<Row> rows = new List<Row>();
        List<Row> view = new List<Row>();
        readonly DataGridView grid;
        readonly TextBox txtSearch = new TextBox(), txtTry = new TextBox();
        readonly NumericUpDown numTry = new NumericUpDown();
        readonly Label lblCount = UiUtil.Lbl(""), lblTry = new Label(), lblSteps = new Label();
        readonly ToolTip tip = UiUtil.Tip();
        /// <summary>Registerkarten „Liste“ (und ab Schritt 2 „Ideen“).</summary>
        internal readonly TabControl Tabs = new TabControl();
        int sortCol = -1;
        bool sortDesc, dirty;
        string lastTry = "", lastSteps = "";
        /// <summary>true, wenn die Liste gespeichert wurde.</summary>
        public bool Saved;

        static string ArtText(bool omit) { return L.T(omit ? "weglassen" : "abkürzen"); }

        public static string SourceText(AbbrSource s)
        {
            switch (s)
            {
                case AbbrSource.Factory: return L.T("ab Werk");
                case AbbrSource.FactoryChanged: return L.T("ab Werk, geändert");
                case AbbrSource.Idea: return L.T("aus Ideenspeicher");
                default: return L.T("eigene");
            }
        }

        public AbbrForm(int maxName)
        {
            Settings.Refresh();   // was ein anderes Programmfenster aus diesem Ordner inzwischen gespeichert hat
            foreach (AbbrEntry e in Abbr.Load()) rows.Add(new Row { E = e, Omit = e.Omit });
            Text = L.T("Abkürzungen");
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(960, 720); MinimumSize = new Size(720, 520);
            MinimizeBox = false; ShowInTaskbar = false;

            var layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill; layout.ColumnCount = 1; layout.RowCount = 2; layout.Padding = new Padding(8);
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Tabs.Dock = DockStyle.Fill;
            var page = new TabPage(L.T("Liste"));
            Tabs.TabPages.Add(page);
            layout.Controls.Add(Tabs, 0, 0);

            // --- Registerkarte „Liste“ ---
            var t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill; t.ColumnCount = 1; t.RowCount = 4; t.Padding = new Padding(6);
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var intro = new Label();
            intro.AutoSize = true; intro.MaximumSize = new Size(890, 0); intro.Margin = new Padding(3, 0, 3, 6);
            intro.Text = L.T("Beim Kürzen zu langer Namen ersetzt das Programm jede Langform durch ihre Kurzform. Wörter der Art „weglassen“ fallen ersatzlos weg – nur bei zu langen Namen und nur, solange der Name danach noch mindestens 6 Zeichen hat. Die Liste gilt für alle, die das Programm aus diesem Ordner starten.");
            t.Controls.Add(intro, 0, 0);

            var bar = UiUtil.Flow();
            var ls = UiUtil.Lbl("Suchen:");
            txtSearch.Width = 200; txtSearch.Margin = new Padding(3, 4, 3, 3);
            UiUtil.Hint(tip, ls, "Zeigt nur Einträge, deren Lang- oder Kurzform diesen Text enthält.");
            UiUtil.Hint(tip, txtSearch, "Zeigt nur Einträge, deren Lang- oder Kurzform diesen Text enthält.");
            var bNew = UiUtil.Btn("Neu", delegate { AddRow(); });
            UiUtil.Hint(tip, bNew, "Fügt eine Zeile hinzu: Langform eintragen, Art wählen und bei „abkürzen“ die Kurzform.");
            var bDel = UiUtil.Btn("Löschen", delegate { DeleteSelected(); });
            UiUtil.Hint(tip, bDel, "Entfernt die markierten Zeilen. Übernommen wird das erst mit „Speichern“.");
            var bImp = UiUtil.Btn("Importieren…", delegate { ImportFile(); });
            UiUtil.Hint(tip, bImp, "Liest eine Textdatei mit Zeilen „Langform=Kurzform“ (leere Kurzform = weglassen, # = Kommentar). Neue Einträge kommen dazu; bei gleicher Langform wird die Kurzform übernommen.");
            var bExp = UiUtil.Btn("Exportieren…", delegate { ExportFile(); });
            UiUtil.Hint(tip, bExp, "Speichert die eingeschalteten Einträge als Textdatei, z. B. zum Weitergeben an Kollegen.");
            var bRes = UiUtil.Btn("Abkürzungen ab Werk wiederherstellen…", delegate { RestoreDefaults(); });
            UiUtil.Hint(tip, bRes, "Holt gelöschte, geänderte und ausgeschaltete Einträge ab Werk zurück. Eigene Einträge bleiben, wie sie sind.");
            lblCount.Margin = new Padding(12, 7, 3, 3); lblCount.ForeColor = SystemColors.GrayText;
            bar.Controls.AddRange(new Control[] { ls, txtSearch, bNew, bDel, bImp, bExp, bRes, lblCount });
            t.Controls.Add(bar, 0, 1);

            grid = UiUtil.Grid(true);
            grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            grid.Columns.Add(UiUtil.Chk("An", 45));
            var cArt = new DataGridViewComboBoxColumn();
            cArt.HeaderText = L.T("Art"); cArt.Width = 105; cArt.FlatStyle = FlatStyle.Flat; cArt.SortMode = DataGridViewColumnSortMode.Programmatic;
            cArt.Items.Add(ArtText(false)); cArt.Items.Add(ArtText(true));
            grid.Columns.Add(cArt);
            grid.Columns.Add(UiUtil.Col("Langform", 280, false));
            grid.Columns.Add(UiUtil.Col("Kurzform", 150, false));
            var cSaves = UiUtil.Col("spart", 60, true);
            cSaves.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            grid.Columns.Add(cSaves);
            grid.Columns.Add(UiUtil.Col("Herkunft", 160, true));
            grid.Columns[0].ToolTipText = L.T("Ausgeschaltete Einträge bleiben in der Liste, werden beim Kürzen aber nicht verwendet.");
            grid.Columns[1].ToolTipText = L.T("abkürzen = Langform wird durch die Kurzform ersetzt; weglassen = das Wort fällt ersatzlos weg (nur bei zu langen Namen, der Name behält mindestens 6 Zeichen).");
            grid.Columns[2].ToolTipText = L.T("Das Wort (oder die Wortfolge), das ersetzt wird – nur als ganzes Wort, Groß-/Kleinschreibung egal.");
            grid.Columns[3].ToolTipText = L.T("Ersatz für die Langform; muss kürzer sein. Bei „weglassen“ leer.");
            grid.Columns[4].ToolTipText = L.T("So viele Zeichen spart der Eintrag je Vorkommen.");
            grid.Columns[5].ToolTipText = L.T("ab Werk = mit dem Programm geliefert; eigene = selbst angelegt; aus Ideenspeicher = aus einem Vorschlag übernommen.");
            grid.CellValueNeeded += delegate (object s, DataGridViewCellValueEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= view.Count) return;
                Row r = view[e.RowIndex];
                switch (e.ColumnIndex)
                {
                    case 0: e.Value = r.E.On; break;
                    case 1: e.Value = ArtText(r.Omit); break;
                    case 2: e.Value = r.E.Long; break;
                    case 3: e.Value = r.Omit ? "" : r.E.Short; break;
                    case 4: e.Value = Saves(r) > 0 ? Saves(r).ToString() : ""; break;
                    case 5: e.Value = SourceText(r.E.Source); break;
                }
            };
            grid.CellValuePushed += delegate (object s, DataGridViewCellValueEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= view.Count) return;
                Row r = view[e.RowIndex];
                string v = Convert.ToString(e.Value ?? "");
                switch (e.ColumnIndex)
                {
                    case 0: r.E.On = e.Value is bool && (bool)e.Value; break;
                    case 1:
                        bool omit = v == ArtText(true);
                        if (omit && !r.Omit) { r.Kept = r.E.Short; r.E.Short = ""; }
                        else if (!omit && r.Omit) r.E.Short = r.Kept;
                        r.Omit = omit;
                        break;
                    case 2: r.E.Long = v.Trim(); break;
                    case 3: r.E.Short = v.Trim(); break;
                    default: return;
                }
                r.Error = null;
                Abbr.Reclassify(r.E);
                dirty = true;
                grid.InvalidateRow(e.RowIndex);
                UpdateCount();
                UpdateTry();
            };
            grid.CellBeginEdit += delegate (object s, DataGridViewCellCancelEventArgs e)
            {
                // bei „weglassen“ gibt es keine Kurzform
                if (e.ColumnIndex == 3 && e.RowIndex >= 0 && e.RowIndex < view.Count && view[e.RowIndex].Omit) e.Cancel = true;
            };
            grid.CellFormatting += delegate (object s, DataGridViewCellFormattingEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= view.Count) return;
                Row r = view[e.RowIndex];
                if (r.Error != null) e.CellStyle.BackColor = Color.FromArgb(255, 222, 222);
                else if (e.ColumnIndex == 3 && r.Omit) e.CellStyle.BackColor = Color.FromArgb(238, 238, 238);
                if (e.ColumnIndex == 5 && r.E.Source == AbbrSource.Factory) e.CellStyle.ForeColor = SystemColors.GrayText;
                if (!r.E.On && e.ColumnIndex >= 1) e.CellStyle.ForeColor = SystemColors.GrayText;
            };
            grid.CellToolTipTextNeeded += delegate (object s, DataGridViewCellToolTipTextNeededEventArgs e)
            {
                if (e.RowIndex >= 0 && e.RowIndex < view.Count && view[e.RowIndex].Error != null) e.ToolTipText = view[e.RowIndex].Error;
            };
            grid.CurrentCellDirtyStateChanged += delegate
            {
                if (grid.IsCurrentCellDirty && (grid.CurrentCell is DataGridViewCheckBoxCell || grid.CurrentCell is DataGridViewComboBoxCell))
                    grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            grid.DataError += delegate (object s, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; };
            grid.ColumnHeaderMouseClick += delegate (object s, DataGridViewCellMouseEventArgs e)
            {
                grid.EndEdit();
                sortDesc = sortCol == e.ColumnIndex && !sortDesc;
                sortCol = e.ColumnIndex;
                foreach (DataGridViewColumn c in grid.Columns) c.HeaderCell.SortGlyphDirection = SortOrder.None;
                grid.Columns[sortCol].HeaderCell.SortGlyphDirection = sortDesc ? SortOrder.Descending : SortOrder.Ascending;
                ApplyView();
            };
            grid.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Delete && !grid.IsCurrentCellInEditMode) { DeleteSelected(); e.Handled = true; }
            };
            t.Controls.Add(grid, 0, 2);

            // --- Ausprobieren ---
            var gTry = new GroupBox();
            gTry.Text = L.T("Ausprobieren"); gTry.Dock = DockStyle.Fill; gTry.AutoSize = true; gTry.Padding = new Padding(8, 4, 8, 6);
            var tt = new TableLayoutPanel();
            tt.Dock = DockStyle.Fill; tt.AutoSize = true; tt.ColumnCount = 4;
            tt.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tt.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tt.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tt.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var lt = UiUtil.Lbl("Name (ohne Endung):");
            txtTry.Dock = DockStyle.Fill; txtTry.Margin = new Padding(3, 4, 3, 3);
            var ln = UiUtil.Lbl("Max. Länge:");
            numTry.Minimum = 8; numTry.Maximum = 255; numTry.Value = Math.Max(8, Math.Min(255, maxName)); numTry.Width = 70; numTry.Margin = new Padding(3, 4, 3, 3);
            string tryHint = "Zeigt sofort, wie ein Name mit der Liste in diesem Fenster gekürzt würde – auch schon vor dem Speichern. Claude wird dabei nicht gefragt.";
            foreach (Control c in new Control[] { lt, txtTry, ln, numTry }) UiUtil.Hint(tip, c, tryHint);
            tt.Controls.Add(lt, 0, 0); tt.Controls.Add(txtTry, 1, 0); tt.Controls.Add(ln, 2, 0); tt.Controls.Add(numTry, 3, 0);
            lblTry.AutoSize = true; lblTry.Margin = new Padding(3, 6, 3, 0); lblTry.Font = new Font(Font, FontStyle.Bold);
            lblSteps.AutoSize = true; lblSteps.MaximumSize = new Size(880, 0); lblSteps.Margin = new Padding(3, 2, 3, 3); lblSteps.ForeColor = Color.FromArgb(70, 70, 70);
            tt.Controls.Add(lblTry, 0, 1); tt.SetColumnSpan(lblTry, 4);
            tt.Controls.Add(lblSteps, 0, 2); tt.SetColumnSpan(lblSteps, 4);
            gTry.Controls.Add(tt);
            t.Controls.Add(gTry, 0, 3);
            txtTry.TextChanged += delegate { UpdateTry(); };
            numTry.ValueChanged += delegate { UpdateTry(); };
            page.Controls.Add(t);
            BuildIdeas();

            // --- Speichern / Abbrechen ---
            var bottom = new FlowLayoutPanel();
            bottom.FlowDirection = FlowDirection.RightToLeft; bottom.AutoSize = true; bottom.Dock = DockStyle.Fill;
            var cancel = UiUtil.Btn("Abbrechen", null); cancel.DialogResult = DialogResult.Cancel;
            var ok = UiUtil.Btn("Speichern", delegate { SaveList(); });
            ok.Font = new Font(Font, FontStyle.Bold);
            UiUtil.Hint(tip, ok, "Prüft alle Zeilen und speichert die Liste. Sie gilt sofort – beim nächsten Erzeugen von Vorschlägen.");
            UiUtil.Hint(tip, cancel, "Schließt das Fenster, ohne die Liste zu ändern.");
            bottom.Controls.Add(cancel); bottom.Controls.Add(ok);
            layout.Controls.Add(bottom, 0, 1);
            Controls.Add(layout);
            CancelButton = cancel;

            FormClosing += delegate (object s, FormClosingEventArgs e)
            {
                if (DialogResult == DialogResult.OK || !dirty) return;
                if (UiUtil.Box(this, L.T("Die Änderungen an der Liste werden verworfen.") + "\r\n\r\n" + L.T("Fortfahren?"), Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) e.Cancel = true;
            };
            txtSearch.TextChanged += delegate { ApplyView(); };
            ApplyView();
            UpdateTry();
        }

        static int Saves(Row r)
        {
            string lng = (r.E.Long ?? "").Trim();
            return lng.Length == 0 ? 0 : r.Omit ? lng.Length : lng.Length - (r.E.Short ?? "").Trim().Length;
        }

        void ApplyView()
        {
            string q = txtSearch.Text.Trim();
            IEnumerable<Row> v = rows;
            if (q.Length > 0)
                v = v.Where(r => (r.E.Long ?? "").IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0 || (r.E.Short ?? "").IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0);
            if (sortCol >= 0)
            {
                Func<Row, object> key;
                switch (sortCol)
                {
                    case 0: key = r => r.E.On; break;
                    case 1: key = r => r.Omit; break;
                    case 3: key = r => r.Omit ? "" : r.E.Short; break;
                    case 4: key = r => Saves(r); break;
                    case 5: key = r => SourceText(r.E.Source); break;
                    default: key = r => r.E.Long; break;
                }
                IComparer<object> cmp = Comparer<object>.Create((a, b) => a is string && b is string
                    ? StringComparer.CurrentCultureIgnoreCase.Compare((string)a, (string)b) : Comparer<object>.Default.Compare(a, b));
                v = sortDesc ? v.OrderByDescending(key, cmp) : v.OrderBy(key, cmp);
            }
            view = v.ToList();
            grid.RowCount = 0;
            grid.RowCount = view.Count;
            grid.Invalidate();
            UpdateCount();
        }

        void UpdateCount()
        {
            string s = L.F("{0} Einträge · {1} eingeschaltet", rows.Count.ToString("N0"), rows.Count(r => r.E.On).ToString("N0"));
            if (view.Count < rows.Count) s += " · " + L.F("{0} angezeigt", view.Count.ToString("N0"));
            lblCount.Text = s;
        }

        void AddRow()
        {
            grid.EndEdit();
            txtSearch.Text = "";
            var r = new Row { E = new AbbrEntry { Source = AbbrSource.Own } };
            rows.Add(r);
            dirty = true;
            ApplyView();
            int i = view.IndexOf(r);
            if (i < 0) return;
            grid.CurrentCell = grid[2, i];
            grid.BeginEdit(true);
        }

        void DeleteSelected()
        {
            grid.EndEdit();
            var sel = grid.SelectedCells.Cast<DataGridViewCell>().Select(c => c.RowIndex).Distinct()
                .Where(i => i >= 0 && i < view.Count).Select(i => view[i]).ToList();
            if (sel.Count == 0) return;
            string what = sel.Count == 1 ? L.F("„{0}“ wird aus der Liste entfernt.", sel[0].E.Long) : L.F("{0} Einträge werden aus der Liste entfernt.", sel.Count);
            if (UiUtil.Box(this, what + " " + L.T("Übernommen wird das erst mit „Speichern“.") + "\r\n\r\n" + L.T("Fortfahren?"), Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            foreach (Row r in sel) rows.Remove(r);
            dirty = true;
            ApplyView();
            UpdateTry();
        }

        // Ergebnis von Import oder „ab Werk wiederherstellen“ in die Zeilen übernehmen; unveränderte Zeilen behalten ihre Art
        // (sonst würde eine neue Zeile ohne Kurzform still zu „weglassen“)
        void Sync(List<AbbrEntry> list, Dictionary<AbbrEntry, string> before)
        {
            foreach (AbbrEntry e in list)
            {
                Row r = rows.FirstOrDefault(x => ReferenceEquals(x.E, e));
                string was;
                if (r == null) rows.Add(new Row { E = e, Omit = e.Omit });
                else if (!before.TryGetValue(e, out was) || was != (e.On ? "1" : "0") + "|" + e.Short) { r.Omit = e.Omit; r.Error = null; }
            }
            ApplyView();
            UpdateTry();
        }

        static string FileFilter() { return L.T("Textdateien") + " (*.txt)|*.txt|" + L.T("Alle Dateien") + " (*.*)|*.*"; }

        void ImportFile()
        {
            grid.EndEdit();
            using (var dlg = new OpenFileDialog())
            {
                dlg.Filter = FileFilter(); dlg.Title = L.T("Abkürzungen importieren");
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                List<AbbrEntry> incoming;
                try { incoming = Abbr.ParseText(File.ReadAllText(dlg.FileName, Encoding.UTF8)); }
                catch (Exception ex) { UiUtil.Box(this, L.T("Die Datei konnte nicht gelesen werden:") + "\r\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                int added, changed;
                ImportEntries(incoming, out added, out changed);
                UiUtil.Box(this, L.F("{0} neu, {1} geändert.", added, changed), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        void ImportEntries(List<AbbrEntry> incoming, out int added, out int changed)
        {
            List<AbbrEntry> list = rows.Select(r => r.E).ToList();
            Dictionary<AbbrEntry, string> before = Snapshot();
            Abbr.Import(list, incoming, out added, out changed);
            if (added + changed > 0) dirty = true;
            Sync(list, before);
        }

        // Kurzform und Schalter je Eintrag vor Import oder Wiederherstellen – nur geänderte Zeilen bekommen danach die Art des Eintrags
        Dictionary<AbbrEntry, string> Snapshot()
        {
            return rows.ToDictionary(r => r.E, r => (r.E.On ? "1" : "0") + "|" + r.E.Short);
        }

        void ExportFile()
        {
            grid.EndEdit();
            using (var dlg = new SaveFileDialog())
            {
                dlg.Filter = FileFilter(); dlg.Title = L.T("Abkürzungen exportieren"); dlg.FileName = L.T("Abkürzungen") + ".txt";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(dlg.FileName, Abbr.ToText(rows.Select(r => r.E).ToList()), new UTF8Encoding(true)); }
                catch (Exception ex) { UiUtil.Box(this, L.T("Die Datei konnte nicht gespeichert werden:") + "\r\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        void RestoreDefaults()
        {
            grid.EndEdit();
            if (UiUtil.Box(this, L.T("Gelöschte, geänderte und ausgeschaltete Einträge ab Werk werden zurückgeholt. Eigene Einträge bleiben, wie sie sind.") + "\r\n\r\n" + L.T("Fortfahren?"),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            int n = RestoreEntries();
            UiUtil.Box(this, L.F("{0} Einträge ab Werk zurückgeholt.", n), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        int RestoreEntries()
        {
            List<AbbrEntry> list = rows.Select(r => r.E).ToList();
            Dictionary<AbbrEntry, string> before = Snapshot();
            int n = Abbr.RestoreDefaults(list);
            if (n > 0) dirty = true;
            Sync(list, before);
            return n;
        }

        /// <summary>Testmodus: Zeile mit Langform, Art „abkürzen“ und noch ohne Kurzform (wie nach „Neu“ und Eintippen der Langform).</summary>
        internal void TestNewRow(string lng)
        {
            rows.Add(new Row { E = new AbbrEntry { Long = lng, Short = "", Source = AbbrSource.Own }, Omit = false });
            ApplyView();
        }

        /// <summary>Testmodus: Import ohne Dateiauswahl.</summary>
        internal void TestImport(List<AbbrEntry> incoming) { int a, c; ImportEntries(incoming, out a, out c); }

        /// <summary>Testmodus: „ab Werk wiederherstellen“ ohne Rückfrage.</summary>
        internal void TestRestore() { RestoreEntries(); }

        /// <summary>Testmodus: Art einer Zeile (true = weglassen), null = Zeile fehlt.</summary>
        internal bool? TestOmit(string lng)
        {
            Row r = rows.FirstOrDefault(x => string.Equals(x.E.Long, lng, StringComparison.OrdinalIgnoreCase));
            return r == null ? (bool?)null : r.Omit;
        }

        void SaveList()
        {
            grid.EndEdit();
            foreach (Row r in rows)
            {
                r.E.Long = (r.E.Long ?? "").Trim();
                r.E.Short = r.Omit ? "" : (r.E.Short ?? "").Trim();
            }
            // ganz leere Zeilen (z. B. „Neu“ ohne Eingabe) fallen still weg
            rows.RemoveAll(r => r.E.Long.Length == 0 && r.E.Short.Length == 0);
            List<AbbrEntry> list = rows.Select(r => r.E).ToList();
            int bad = 0;
            foreach (Row r in rows)
            {
                r.Error = !r.Omit && r.E.Short.Length == 0 && r.E.Long.Length > 0
                    ? L.T("Die Kurzform fehlt – oder als Art „weglassen“ wählen.") : Abbr.Check(list, r.E);
                if (r.Error != null) bad++;
            }
            if (bad > 0)
            {
                txtSearch.Text = "";
                ApplyView();
                int i = view.FindIndex(r => r.Error != null);
                if (i >= 0) grid.CurrentCell = grid[2, i];
                UiUtil.Box(this, L.F("{0} Einträge sind ungültig und rot markiert. Der Mauszeiger auf der Zeile zeigt den Grund.", bad), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!Abbr.Save(list) && !Settings.ReadOnly)
                UiUtil.Box(this, L.T("Die Liste konnte nicht in der Einstellungsdatei im Programmordner gespeichert werden (keine Schreibrechte). Sie gilt nur bis zum Beenden des Programms."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Saved = true;
            dirty = false;
            DialogResult = DialogResult.OK;
        }

        void UpdateTry()
        {
            string name = txtTry.Text.Trim();
            if (name.Length == 0)
            {
                lblTry.Text = L.T("Einen Namen eintippen, um das Kürzen mit dieser Liste auszuprobieren.");
                lblSteps.Text = "";
                lastTry = ""; lastSteps = "";
                return;
            }
            var act = rows.Where(r => r.E.On && (r.E.Long ?? "").Trim().Length > 0 && (r.Omit || (r.E.Short ?? "").Trim().Length > 0))
                .Select(r => new KeyValuePair<string, string>(r.E.Long.Trim(), r.Omit ? "" : r.E.Short.Trim()))
                .OrderByDescending(kv => kv.Key.Length).ToList();
            var log = new Rules.ShortenLog();
            lastTry = Rules.Shorten(name, (int)numTry.Value, "", act, true, null, log);
            lblTry.Text = L.F("Ergebnis: {0} ({1} Zeichen)", lastTry, lastTry.Length);
            var steps = log.Steps.Select(x => "• " + x).ToList();
            if (log.Cut) steps.Add("• " + L.T("Am Ende abgeschnitten – die Liste reicht für diesen Namen nicht."));
            if (steps.Count == 0) steps.Add(L.T("Keine Änderung nötig."));
            lastSteps = string.Join("\r\n", steps);
            lblSteps.Text = lastSteps;
        }

        /// <summary>Testmodus: Namen und Länge im Feld „Ausprobieren“ eintragen.</summary>
        internal void TestTry(string name, int max)
        {
            numTry.Value = Math.Max(numTry.Minimum, Math.Min(numTry.Maximum, max));
            txtTry.Text = name;
            UpdateTry();
        }

        /// <summary>Testmodus: Zeilenzahl und Ergebnis des Ausprobierens als Text.</summary>
        internal string Dump()
        {
            return @"Zeilen: " + rows.Count + "\r\n" + @"Ergebnis: " + lastTry + "\r\n" + lastSteps + "\r\n";
        }

        // ---------- Registerkarte „Ideen“ (Ideenspeicher) ----------
        TabPage pageIdeas;
        DataGridView ideaGrid;
        readonly TextBox txtIdeaSearch = new TextBox();
        readonly CheckBox cbRejected = new CheckBox();
        readonly Label lblIdeaCount = UiUtil.Lbl(""), lblIdeaStatus = new Label();
        List<Idea> ideaView = new List<Idea>();
        readonly HashSet<string> marked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> aiNotes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly List<Control> ideaButtons = new List<Control>();
        bool ideasLoaded;

        static string IdeaOriginText(IdeaOrigin o)
        {
            return o == IdeaOrigin.Ai ? L.T("KI") : o == IdeaOrigin.Manual ? L.T("von Hand") : "";
        }

        void BuildIdeas()
        {
            pageIdeas = new TabPage(L.T("Ideen"));
            Tabs.TabPages.Add(pageIdeas);
            var t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill; t.ColumnCount = 1; t.RowCount = 4; t.Padding = new Padding(6);
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var intro = new Label();
            intro.AutoSize = true; intro.MaximumSize = new Size(890, 0); intro.Margin = new Padding(3, 0, 3, 6);
            intro.Text = L.T("Lange Wörter (ab 8 Buchstaben) aus allen eingelesenen Ordnern – die Wörter, die am häufigsten in zu langen Namen stecken, stehen oben. Vorschlag eintragen oder von Claude holen und übernehmen, das Wort ganz weglassen oder verwerfen (z. B. Kunden- und Firmennamen). Übernommene Wörter landen in der Liste und gelten nach „Speichern“.");
            t.Controls.Add(intro, 0, 0);

            var bar = UiUtil.Flow();
            var ls = UiUtil.Lbl("Suchen:");
            txtIdeaSearch.Width = 160; txtIdeaSearch.Margin = new Padding(3, 4, 3, 3);
            UiUtil.Hint(tip, ls, "Zeigt nur Wörter, die diesen Text enthalten.");
            UiUtil.Hint(tip, txtIdeaSearch, "Zeigt nur Wörter, die diesen Text enthalten.");
            cbRejected.Text = L.T("Verworfene anzeigen"); cbRejected.AutoSize = true; cbRejected.Margin = new Padding(8, 6, 3, 3);
            UiUtil.Hint(tip, cbRejected, "Zeigt auch verworfene Wörter (grau). „Verwerfen“ auf einem verworfenen Wort lässt es wieder zu.");
            var bTake = UiUtil.Btn("In Liste übernehmen", delegate { TakeIdeas(false); });
            UiUtil.Hint(tip, bTake, "Übernimmt die markierten Wörter (ohne Markierung: die aktuelle Zeile) mit ihrem Vorschlag als Abkürzung in die Liste.");
            var bOmit = UiUtil.Btn("Weglassen", delegate { TakeIdeas(true); });
            UiUtil.Hint(tip, bOmit, "Übernimmt die markierten Wörter als „weglassen“: Sie dürfen beim Kürzen zu langer Namen ersatzlos wegfallen.");
            var bReject = UiUtil.Btn("Verwerfen", delegate { RejectIdeas(); });
            UiUtil.Hint(tip, bReject, "Blendet die markierten Wörter dauerhaft aus (z. B. Kunden- und Firmennamen). Bei verworfenen Wörtern: wieder zulassen.");
            var bAi = UiUtil.Btn("KI-Vorschläge für markierte…", delegate { AskAi(); });
            UiUtil.Hint(tip, bAi, "Fragt Claude nach einer Abkürzung für die markierten Wörter. Gesendet werden nur die Wörter und die eingeschalteten Abkürzungen als Vorbild – keine Namen, keine Pfade.");
            var bFolders = UiUtil.Btn("Gezählte Ordner…", delegate { ShowFolders(); });
            UiUtil.Hint(tip, bFolders, "Zeigt, welche Ordner gezählt wurden; einzelne lassen sich herausnehmen.");
            lblIdeaCount.Margin = new Padding(12, 7, 3, 3); lblIdeaCount.ForeColor = SystemColors.GrayText;
            bar.Controls.AddRange(new Control[] { ls, txtIdeaSearch, cbRejected, bTake, bOmit, bReject, bAi, bFolders, lblIdeaCount });
            ideaButtons.AddRange(new Control[] { bTake, bOmit, bReject, bAi, bFolders });
            t.Controls.Add(bar, 0, 1);

            ideaGrid = UiUtil.Grid(true);
            ideaGrid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            ideaGrid.Columns.Add(UiUtil.Chk("", 32));
            ideaGrid.Columns.Add(UiUtil.Col("Wort", 260, true));
            var cN = UiUtil.Col("Namen", 70, true); cN.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            var cT = UiUtil.Col("davon zu lang", 125, true); cT.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            ideaGrid.Columns.Add(cN); ideaGrid.Columns.Add(cT);
            ideaGrid.Columns.Add(UiUtil.Col("Vorschlag", 150, false));
            ideaGrid.Columns.Add(UiUtil.Col("Herkunft", 90, true));
            ideaGrid.Columns[0].ToolTipText = L.T("Markierte Wörter bearbeiten die Knöpfe oben.");
            ideaGrid.Columns[2].ToolTipText = L.T("In so vielen Datei- und Ordnernamen kommt das Wort vor.");
            ideaGrid.Columns[3].ToolTipText = L.T("Davon so viele Namen, die beim letzten Einlesen als zu lang gemeldet wurden.");
            ideaGrid.Columns[4].ToolTipText = L.T("Kurzform für das Wort – selbst eintragen oder von Claude holen. Wird sofort gemerkt.");
            ideaGrid.Columns[5].ToolTipText = L.T("Woher der Vorschlag stammt: KI = Claude, von Hand = selbst eingetragen.");
            ideaGrid.Columns[4].DefaultCellStyle.BackColor = Color.FromArgb(255, 253, 231);
            ideaGrid.CellValueNeeded += delegate (object s, DataGridViewCellValueEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= ideaView.Count) return;
                Idea i = ideaView[e.RowIndex];
                switch (e.ColumnIndex)
                {
                    case 0: e.Value = marked.Contains(i.Word); break;
                    case 1: e.Value = i.Word; break;
                    case 2: e.Value = i.Names.ToString("N0"); break;
                    case 3: e.Value = i.TooLong.ToString("N0"); break;
                    case 4: e.Value = i.Draft; break;
                    case 5: e.Value = i.Rejected ? L.T("verworfen") : IdeaOriginText(i.Origin); break;
                }
            };
            ideaGrid.CellValuePushed += delegate (object s, DataGridViewCellValueEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= ideaView.Count) return;
                Idea i = ideaView[e.RowIndex];
                if (e.ColumnIndex == 0)
                {
                    if (e.Value is bool && (bool)e.Value) marked.Add(i.Word); else marked.Remove(i.Word);
                }
                else if (e.ColumnIndex == 4)
                {
                    string v = Convert.ToString(e.Value ?? "").Trim();
                    if (v == i.Draft) return;
                    i.Draft = v;
                    i.Origin = v.Length == 0 ? IdeaOrigin.None : IdeaOrigin.Manual;
                    aiNotes.Remove(i.Word);
                    WordStats.SetDraft(i.Word, v, IdeaOrigin.Manual);
                    SetIdeaStatus("");
                }
                ideaGrid.InvalidateRow(e.RowIndex);
                UpdateIdeaCount();
            };
            Font bold = new Font(ideaGrid.Font, FontStyle.Bold);
            ideaGrid.CellFormatting += delegate (object s, DataGridViewCellFormattingEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= ideaView.Count) return;
                Idea i = ideaView[e.RowIndex];
                if (e.ColumnIndex == 4) e.CellStyle.BackColor = Color.FromArgb(255, 253, 231);   // änderbar – auch in den abwechselnd gefärbten Zeilen
                if (i.Rejected) e.CellStyle.ForeColor = SystemColors.GrayText;
                else if (e.ColumnIndex == 5 && i.Origin == IdeaOrigin.Ai) e.CellStyle.ForeColor = Color.FromArgb(110, 40, 170);
                if (e.ColumnIndex == 3 && i.TooLong > 0 && !i.Rejected) e.CellStyle.Font = bold;
            };
            ideaGrid.CellToolTipTextNeeded += delegate (object s, DataGridViewCellToolTipTextNeededEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= ideaView.Count || e.ColumnIndex != 5) return;
                string note;
                if (aiNotes.TryGetValue(ideaView[e.RowIndex].Word, out note) && note.Length > 0) e.ToolTipText = note;
            };
            ideaGrid.CurrentCellDirtyStateChanged += delegate
            {
                if (ideaGrid.IsCurrentCellDirty && ideaGrid.CurrentCell is DataGridViewCheckBoxCell) ideaGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            t.Controls.Add(ideaGrid, 0, 2);

            lblIdeaStatus.AutoSize = true; lblIdeaStatus.MaximumSize = new Size(890, 0); lblIdeaStatus.Margin = new Padding(3, 6, 3, 3);
            lblIdeaStatus.ForeColor = Color.FromArgb(0, 70, 140);
            t.Controls.Add(lblIdeaStatus, 0, 3);
            pageIdeas.Controls.Add(t);

            txtIdeaSearch.TextChanged += delegate { ApplyIdeaView(false); };
            cbRejected.CheckedChanged += delegate { ApplyIdeaView(true); };
            // bei jedem Wechsel neu: in der Liste gelöschte Wörter erscheinen wieder als Idee
            Tabs.SelectedIndexChanged += delegate { if (Tabs.SelectedTab == pageIdeas) { if (ideasLoaded) ApplyIdeaView(true); else LoadIdeasOnce(); } };
            FormClosed += delegate { if (aiProgress != null) aiProgress.Cancel = true; };
        }

        /// <summary>Öffnet die Registerkarte „Ideen“.</summary>
        internal void ShowIdeas()
        {
            Tabs.SelectedTab = pageIdeas;
            LoadIdeasOnce();
        }

        void LoadIdeasOnce()
        {
            if (ideasLoaded) return;
            ideasLoaded = true;
            // beim ersten Öffnen: vorhandene Befundlisten auswerten – im Hintergrund, große Befundlisten brauchen etwas
            lblIdeaStatus.Text = L.T("Werte die gespeicherten Befundlisten aus …");
            UiUtil.Pumped(this, delegate { WordStats.FillFromCaches(); return true; });
            SetIdeaStatus("");
            ApplyIdeaView(true);
        }

        // Statuszeile der Registerkarte; konnte der Ideenspeicher zuletzt nicht schreiben, steht das dahinter (rot)
        void SetIdeaStatus(string text)
        {
            string err = WordStats.LastWriteError;
            lblIdeaStatus.ForeColor = err == null ? Color.FromArgb(0, 70, 140) : Color.FromArgb(190, 30, 30);
            lblIdeaStatus.Text = err == null ? text : (text.Length > 0 ? text + " " : "") + L.T("Der Ideenspeicher konnte nicht gespeichert werden:") + " " + err;
        }

        List<Idea> allIdeas = new List<Idea>();

        // reload = neu aus dem Ideenspeicher holen; Wörter, die in der Arbeitskopie der Liste stehen, fehlen
        void ApplyIdeaView(bool reload)
        {
            if (!ideasLoaded) return;
            if (reload) allIdeas = WordStats.Ideas(rows.Select(r => r.E).ToList(), cbRejected.Checked);
            string q = txtIdeaSearch.Text.Trim();
            ideaView = q.Length == 0 ? allIdeas : allIdeas.Where(i => i.Word.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            ideaGrid.RowCount = 0;
            ideaGrid.RowCount = ideaView.Count;
            ideaGrid.Invalidate();
            UpdateIdeaCount();
        }

        void UpdateIdeaCount()
        {
            int n = allIdeas.Count(i => marked.Contains(i.Word));
            string s = L.F("{0} Wörter", allIdeas.Count.ToString("N0"));
            if (ideaView.Count < allIdeas.Count) s += " · " + L.F("{0} angezeigt", ideaView.Count.ToString("N0"));
            if (n > 0) s += " · " + L.F("{0} markiert", n.ToString("N0"));
            lblIdeaCount.Text = s;
        }

        // markierte Wörter, sonst das Wort der aktuellen Zeile
        List<Idea> Targets()
        {
            ideaGrid.EndEdit();
            List<Idea> m = allIdeas.Where(i => marked.Contains(i.Word)).ToList();
            if (m.Count == 0 && ideaGrid.CurrentCell != null && ideaGrid.CurrentCell.RowIndex >= 0 && ideaGrid.CurrentCell.RowIndex < ideaView.Count)
                m.Add(ideaView[ideaGrid.CurrentCell.RowIndex]);
            return m;
        }

        void TakeIdeas(bool omit)
        {
            List<Idea> targets = Targets();
            if (targets.Count == 0) { UiUtil.Box(this, "Bitte zuerst Wörter markieren.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            var problems = new List<string>();
            int taken = 0;
            foreach (Idea i in targets)
            {
                string shrt = omit ? "" : (i.Draft ?? "").Trim();
                if (!omit && shrt.Length == 0) { problems.Add(i.Word + ": " + L.T("kein Vorschlag eingetragen")); continue; }
                var e = new AbbrEntry { Long = i.Word, Short = shrt, Source = AbbrSource.Idea };
                string err = Abbr.Check(rows.Select(r => r.E).ToList(), e);
                if (err != null) { problems.Add(i.Word + ": " + err); continue; }
                rows.Add(new Row { E = e, Omit = omit });
                marked.Remove(i.Word);
                taken++;
            }
            if (taken > 0) { dirty = true; ApplyView(); UpdateTry(); ApplyIdeaView(true); }
            SetIdeaStatus(taken > 0 ? L.F("{0} Wörter in die Liste übernommen – sie gelten nach „Speichern“.", taken) : "");
            if (problems.Count > 0)
                UiUtil.Box(this, L.T("Nicht übernommen:") + "\r\n\r\n" + string.Join("\r\n", problems.Take(20)), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void RejectIdeas()
        {
            List<Idea> targets = Targets();
            if (targets.Count == 0) { UiUtil.Box(this, "Bitte zuerst Wörter markieren.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            foreach (Idea i in targets) { WordStats.Reject(i.Word, !i.Rejected); marked.Remove(i.Word); }
            ApplyIdeaView(true);
            SetIdeaStatus("");
        }

        void AskAi()
        {
            List<Idea> targets = Targets();
            if (targets.Count == 0) { UiUtil.Box(this, "Bitte zuerst Wörter markieren.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            List<string> words = targets.Select(i => i.Word).ToList();
            bool asked = Claude.AskFirst;
            if (asked && UiUtil.Box(this, AiConsentText(words.Count) + "\r\n\r\n" + L.T("Fortfahren?"),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            foreach (Control c in ideaButtons) c.Enabled = false;
            UseWaitCursor = true;
            lblIdeaStatus.Text = L.F("Frage Claude nach Abkürzungen … {0} von {1}", 0, words.Count);
            var p = new Progress();
            aiProgress = p;
            string lang = L.Current;
            System.Threading.Tasks.Task.Run(delegate
            {
                Dictionary<string, KeyValuePair<string, string>> res;
                string err;
                try { err = Claude.SuggestAbbr(words, lang, p, out res); }
                catch (Exception ex) { err = ex.Message; res = new Dictionary<string, KeyValuePair<string, string>>(); }
                // bezahlte Vorschläge sofort merken – auch wenn das Fenster inzwischen geschlossen wurde
                foreach (var kv in res) WordStats.SetDraft(kv.Key, kv.Value.Key, IdeaOrigin.Ai);
                if (IsDisposed || !IsHandleCreated) return;
                try { BeginInvoke((Action)delegate { ShowAiResult(words, asked, res, err); }); }
                catch (InvalidOperationException) { }
            });
        }

        // laufende KI-Anfrage: beim Schließen des Fensters keine weiteren Pakete mehr senden
        Progress aiProgress;

        /// <summary>Text der Rückfrage vor dem Senden an Claude.</summary>
        internal static string AiConsentText(int n)
        {
            return L.F("{0} Wörter werden an Claude gesendet – nur die Wörter und die eingeschalteten Abkürzungen als Vorbild, keine Namen und keine Pfade.", n);
        }

        void ShowAiResult(List<string> words, bool asked, Dictionary<string, KeyValuePair<string, string>> res, string err)
        {
            foreach (Control c in ideaButtons) c.Enabled = true;
            UseWaitCursor = false;
            aiProgress = null;
            foreach (var kv in res) aiNotes[kv.Key] = kv.Value.Value;
            string st = L.F("{0} Vorschläge von Claude erhalten.", res.Count);
            // „gesendet“ nur, wenn die Anfrage durchging (ohne Schlüssel oder bei Fehler im ersten Paket wurde nichts gesendet)
            if (!asked && (err == null || res.Count > 0)) st = L.F("{0} Wörter an Claude gesendet (ohne Rückfrage, einstellbar unter dem Zahnrad).", words.Count) + " " + st;
            SetIdeaStatus(st);
            ApplyIdeaView(true);
            if (err != null) UiUtil.Box(this, err, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void ShowFolders()
        {
            using (var f = new CountedFoldersForm())
            {
                f.ShowDialog(this);
                if (f.Changed) { ApplyIdeaView(true); SetIdeaStatus(""); }
            }
        }

        /// <summary>Testmodus: ein Wort markieren und übernehmen (omit = „Weglassen“).</summary>
        internal void TestTake(string word, bool omit)
        {
            marked.Clear();
            marked.Add(word);
            TakeIdeas(omit);
        }

        /// <summary>Testmodus: steht das Wort in den Ideen?</summary>
        internal bool TestHasIdea(string word)
        {
            return allIdeas.Any(i => string.Equals(i.Word, word, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Testmodus: Zeile der Liste als „Kurzform|Herkunft|Art“, null = fehlt.</summary>
        internal string TestRow(string lng)
        {
            Row r = rows.FirstOrDefault(x => string.Equals(x.E.Long, lng, StringComparison.OrdinalIgnoreCase));
            return r == null ? null : r.E.Short + "|" + r.E.Source + "|" + (r.Omit ? @"weglassen" : @"abkürzen");
        }

        /// <summary>Testmodus: die ersten n Ideen als Text (Wort, Namen, davon zu lang).</summary>
        internal string DumpIdeas(int n)
        {
            return string.Join("\r\n", allIdeas.Take(n).Select(i => i.Word + "\t" + i.Names + "\t" + i.TooLong)) + "\r\n";
        }
    }

    /// <summary>Fenster „Gezählte Ordner“: welche Ordner der Ideenspeicher zählt; einzelne lassen sich herausnehmen.</summary>
    public class CountedFoldersForm : Form
    {
        readonly ListView list = new ListView();
        /// <summary>true, wenn ein Ordner herausgenommen wurde.</summary>
        public bool Changed;

        public CountedFoldersForm()
        {
            Text = L.T("Gezählte Ordner");
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(820, 440); MinimumSize = new Size(500, 300);
            MinimizeBox = false; ShowInTaskbar = false;
            var tip = UiUtil.Tip();

            var t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill; t.ColumnCount = 1; t.RowCount = 3; t.Padding = new Padding(8);
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var intro = new Label();
            intro.AutoSize = true; intro.MaximumSize = new Size(780, 0); intro.Margin = new Padding(3, 0, 3, 6); intro.UseMnemonic = false;
            intro.Text = L.T("Gezählt wird nach jedem „Einlesen & Auditieren“. Liegt ein Ordner in einem anderen, zählt nur der größere. Herausgenommene Ordner werden beim nächsten Einlesen wieder gezählt.");
            t.Controls.Add(intro, 0, 0);

            list.Dock = DockStyle.Fill; list.View = View.Details; list.FullRowSelect = true; list.MultiSelect = true; list.HideSelection = false;
            list.Columns.Add(L.T("Ordner"), 480);
            list.Columns.Add(L.T("Gezählt am"), 140);
            var cn = list.Columns.Add(L.T("Namen"), 90); cn.TextAlign = HorizontalAlignment.Right;
            t.Controls.Add(list, 0, 1);

            var bottom = new FlowLayoutPanel();
            bottom.FlowDirection = FlowDirection.RightToLeft; bottom.AutoSize = true; bottom.Dock = DockStyle.Fill;
            var close = UiUtil.Btn("Schließen", null); close.DialogResult = DialogResult.OK;
            var remove = UiUtil.Btn("Herausnehmen", delegate
            {
                if (list.SelectedItems.Count == 0) return;
                foreach (ListViewItem it in list.SelectedItems) WordStats.Remove((string)it.Tag);
                Changed = true;
                Fill();
            });
            UiUtil.Hint(tip, remove, "Nimmt die markierten Ordner aus der Zählung heraus. Ihre Wörter verschwinden aus den Ideen, bis der Ordner neu eingelesen wird.");
            bottom.Controls.Add(close); bottom.Controls.Add(remove);
            t.Controls.Add(bottom, 0, 2);
            Controls.Add(t);
            AcceptButton = close; CancelButton = close;
            Fill();
        }

        void Fill()
        {
            list.BeginUpdate();
            list.Items.Clear();
            foreach (FolderInfo f in WordStats.Folders())
            {
                var it = new ListViewItem(new[] { f.Root, f.Time.ToString("g"), f.Names.ToString("N0") });
                it.Tag = f.Root;
                list.Items.Add(it);
            }
            list.EndUpdate();
        }
    }

    /// <summary>Fenster „Abkürzung anlegen“ (Rechtsklick im Vorschlagsfenster): ein Wort des alten Namens abkürzen oder weglassen.</summary>
    public class AbbrAddForm : Form
    {
        readonly ComboBox cbWord = new ComboBox();
        readonly RadioButton rbShort = new RadioButton(), rbOmit = new RadioButton();
        readonly TextBox txtShort = new TextBox();
        readonly Label lblInfo = new Label(), lblErr = new Label();
        readonly Proposal prop;
        readonly List<Proposal> all;

        /// <summary>Wörter eines Namens für die Auswahl: ab 3 Zeichen, mit mindestens einem Buchstaben, längste zuerst, ohne Dateiendung.</summary>
        internal static List<string> Words(string name, bool isDir)
        {
            string stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
            var seen = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            return System.Text.RegularExpressions.Regex.Split(stem ?? "", @"[^\p{L}\p{N}]+")
                .Where(w => w.Length >= 3 && w.Any(char.IsLetter) && seen.Add(w))
                .Select((w, i) => new { w, i }).OrderByDescending(x => x.w.Length).ThenBy(x => x.i).Select(x => x.w).ToList();
        }

        /// <summary>Wie viele andere Vorschläge das Wort im alten Namen enthalten (ganze Wörter, Groß-/Kleinschreibung egal).</summary>
        internal static int Affected(string word, List<Proposal> all, Proposal except)
        {
            word = (word ?? "").Trim();
            if (word.Length == 0) return 0;
            var re = new System.Text.RegularExpressions.Regex(Rules.W(word), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return all.Count(p => !ReferenceEquals(p, except) && re.IsMatch(p.OldName ?? ""));
        }

        /// <summary>
        /// Legt einen eigenen Eintrag an und speichert die Liste. Steht das Wort schon ausgeschaltet in der Liste, wird es mit der neuen Kurzform
        /// wieder eingeschaltet. Rückgabe: Fehlermeldung oder null. persisted = in der ini gespeichert.
        /// </summary>
        internal static string Add(string word, string shortForm, out bool persisted)
        {
            persisted = false;
            Settings.Refresh();
            List<AbbrEntry> list = Abbr.Load();
            var e = new AbbrEntry { Long = (word ?? "").Trim(), Short = (shortForm ?? "").Trim(), Source = AbbrSource.Own };
            AbbrEntry off = list.FirstOrDefault(x => !x.On && string.Equals(x.Long.Trim(), e.Long, StringComparison.OrdinalIgnoreCase));
            if (off != null)
            {
                // die übrigen Prüfungen gegen die Liste ohne den ausgeschalteten Eintrag selbst
                string err0 = Abbr.Check(list.Where(x => !ReferenceEquals(x, off)).ToList(), e);
                if (err0 != null) return err0;
                off.On = true;
                off.Short = e.Short;
                Abbr.Reclassify(off);
                persisted = Abbr.Save(list);
                return null;
            }
            string err = Abbr.Check(list, e);
            if (err != null) return err;
            Abbr.Reclassify(e);
            list.Add(e);
            persisted = Abbr.Save(list);
            return null;
        }

        public AbbrAddForm(Proposal p, List<Proposal> all)
        {
            prop = p; this.all = all;
            Text = L.T("Abkürzung anlegen");
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
            var tip = UiUtil.Tip();

            var t = new TableLayoutPanel();
            t.AutoSize = true; t.AutoSizeMode = AutoSizeMode.GrowAndShrink; t.ColumnCount = 2; t.Padding = new Padding(10);
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var lName = new Label();
            lName.AutoSize = true; lName.MaximumSize = new Size(520, 0); lName.Margin = new Padding(3, 0, 3, 8);
            lName.Text = L.T("Alter Name:") + " " + p.OldName;
            t.Controls.Add(lName, 0, 0); t.SetColumnSpan(lName, 2);

            var lw = UiUtil.Lbl("Wort:");
            cbWord.DropDownStyle = ComboBoxStyle.DropDown; cbWord.Width = 300; cbWord.Margin = new Padding(3, 4, 3, 3);
            foreach (string w in Words(p.OldName, p.IsDir)) cbWord.Items.Add(w);
            if (cbWord.Items.Count > 0) cbWord.SelectedIndex = 0;
            string wordHint = "Das Wort aus dem alten Namen, das abgekürzt oder weggelassen werden soll. Es lassen sich auch mehrere Wörter eintippen, z. B. „Kunde Nord“.";
            UiUtil.Hint(tip, lw, wordHint); UiUtil.Hint(tip, cbWord, wordHint);
            t.Controls.Add(lw, 0, 1); t.Controls.Add(cbWord, 1, 1);

            var art = new FlowLayoutPanel();
            art.AutoSize = true; art.WrapContents = false; art.Margin = new Padding(0);
            rbShort.Text = L.T("abkürzen"); rbShort.AutoSize = true; rbShort.Checked = true; rbShort.Margin = new Padding(3, 5, 12, 3);
            rbOmit.Text = L.T("weglassen"); rbOmit.AutoSize = true; rbOmit.Margin = new Padding(3, 5, 3, 3);
            UiUtil.Hint(tip, rbShort, "Das Wort wird beim Kürzen zu langer Namen durch die Kurzform ersetzt.");
            UiUtil.Hint(tip, rbOmit, "Das Wort fällt beim Kürzen zu langer Namen ersatzlos weg – nur solange der Name danach noch mindestens 6 Zeichen hat.");
            art.Controls.Add(rbShort); art.Controls.Add(rbOmit);
            t.Controls.Add(UiUtil.Lbl("Art:"), 0, 2); t.Controls.Add(art, 1, 2);

            var lk = UiUtil.Lbl("Kurzform:");
            txtShort.Width = 160; txtShort.Margin = new Padding(3, 4, 3, 3);
            UiUtil.Hint(tip, lk, "Ersatz für das Wort; muss kürzer sein.");
            UiUtil.Hint(tip, txtShort, "Ersatz für das Wort; muss kürzer sein.");
            t.Controls.Add(lk, 0, 3); t.Controls.Add(txtShort, 1, 3);

            lblInfo.AutoSize = true; lblInfo.Margin = new Padding(3, 8, 3, 3); lblInfo.ForeColor = SystemColors.GrayText;
            t.Controls.Add(lblInfo, 0, 4); t.SetColumnSpan(lblInfo, 2);
            lblErr.AutoSize = true; lblErr.MaximumSize = new Size(520, 0); lblErr.Margin = new Padding(3, 4, 3, 3); lblErr.ForeColor = Color.FromArgb(190, 30, 30);
            t.Controls.Add(lblErr, 0, 5); t.SetColumnSpan(lblErr, 2);

            var bottom = new FlowLayoutPanel();
            bottom.FlowDirection = FlowDirection.RightToLeft; bottom.AutoSize = true; bottom.Dock = DockStyle.Fill; bottom.Margin = new Padding(0, 10, 0, 0);
            var cancel = UiUtil.Btn("Abbrechen", null); cancel.DialogResult = DialogResult.Cancel;
            var ok = UiUtil.Btn("Anlegen", delegate { Create(); });
            ok.Font = new Font(Font, FontStyle.Bold);
            UiUtil.Hint(tip, ok, "Speichert den Eintrag in der Abkürzungsliste und berechnet alle Vorschläge neu. Von Hand geänderte Namen und Häkchen bleiben.");
            bottom.Controls.Add(cancel); bottom.Controls.Add(ok);
            t.Controls.Add(bottom, 0, 6); t.SetColumnSpan(bottom, 2);
            Controls.Add(t);
            AcceptButton = ok; CancelButton = cancel;

            cbWord.TextChanged += delegate { UpdateInfo(); };
            txtShort.TextChanged += delegate { UpdateInfo(); };
            rbOmit.CheckedChanged += delegate { txtShort.Enabled = !rbOmit.Checked; UpdateInfo(); };
            Shown += delegate { txtShort.Focus(); };
            UpdateInfo();
        }

        void UpdateInfo()
        {
            string w = cbWord.Text.Trim(), s = rbOmit.Checked ? "" : txtShort.Text.Trim();
            int saves = Math.Max(0, w.Length - s.Length);
            lblInfo.Text = L.F("spart {0} Zeichen · betrifft {1} weitere Vorschläge", saves, Affected(w, all, prop));
            lblErr.Text = "";
        }

        void Create()
        {
            string w = cbWord.Text.Trim(), s = rbOmit.Checked ? "" : txtShort.Text.Trim();
            if (!rbOmit.Checked && s.Length == 0) { lblErr.Text = L.T("Die Kurzform fehlt – oder als Art „weglassen“ wählen."); txtShort.Focus(); return; }
            bool persisted;
            string err = Add(w, s, out persisted);
            if (err != null) { lblErr.Text = err; return; }
            if (!persisted && !Settings.ReadOnly)
                UiUtil.Box(this, L.T("Die Liste konnte nicht in der Einstellungsdatei im Programmordner gespeichert werden (keine Schreibrechte). Sie gilt nur bis zum Beenden des Programms."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.OK;
        }
    }
}
