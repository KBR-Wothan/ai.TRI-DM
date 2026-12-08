using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ToxArchiv
{
    /// <summary>
    /// Fenster mit eigener Titelleiste: Der Platz der Titelleiste gehört zum Fensterinhalt, damit dort neben
    /// Minimieren, Maximieren und Schließen weitere Knöpfe stehen können. Verschieben, Andocken (auch das
    /// Andocklayout von Windows 11 am Maximieren-Knopf), Doppelklick und Systemmenü übernimmt weiterhin Windows.
    /// </summary>
    public class CaptionForm : Form
    {
        const int WM_NCCALCSIZE = 0x0083, WM_NCHITTEST = 0x0084, WM_NCMOUSEMOVE = 0x00A0, WM_NCLBUTTONDOWN = 0x00A1,
            WM_NCLBUTTONUP = 0x00A2, WM_NCLBUTTONDBLCLK = 0x00A3, WM_NCMOUSELEAVE = 0x02A2;
        internal const int HTCLIENT = 1, HTCAPTION = 2, HTMAXBUTTON = 9, HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTTRANSPARENT = -1;
        const int SM_CYSIZEFRAME = 33, SM_CXPADDEDBORDER = 92;

        /// <summary>Die Titelleiste (oben angedockt).</summary>
        protected readonly CaptionBar Caption;

        public CaptionForm()
        {
            Caption = new CaptionBar(this);
            Controls.Add(Caption);
        }

        /// <summary>Die Titelleiste muss als Erste angedockt werden, damit sie über allem anderen liegt.</summary>
        protected override void OnControlAdded(ControlEventArgs e)
        {
            base.OnControlAdded(e);
            if (Caption != null && e.Control != Caption) Caption.SendToBack();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Rahmen neu berechnen lassen (ohne Titelleiste)
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0020 | 0x0002 | 0x0001 | 0x0004 | 0x0010);
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Caption.Invalidate(); }
        protected override void OnActivated(EventArgs e) { base.OnActivated(e); Caption.Active = true; }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Caption.Active = false; }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Caption.Maximized = WindowState == FormWindowState.Maximized; }

        internal void ToggleMaximize()
        {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        /// <summary>Höhe des Streifens am oberen Rand, an dem sich das Fenster in der Höhe ziehen lässt.</summary>
        int ResizeBorder { get { return GetSystemMetrics(SM_CYSIZEFRAME) + 1; } }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_NCCALCSIZE:
                    if (m.WParam != IntPtr.Zero) { CalcSize(ref m); return; }
                    break;
                case WM_NCHITTEST:
                    base.WndProc(ref m);
                    m.Result = (IntPtr)HitTest(m.Result.ToInt32(), m.LParam);
                    return;
                case WM_NCMOUSEMOVE:
                    // Maximieren-Knopf: Windows meldet ihn als Rahmen (für das Andocklayout), gezeichnet wird er hier
                    bool overMax = m.WParam.ToInt32() == HTMAXBUTTON;
                    Caption.BtnMax.Hot = overMax;
                    if (overMax) { TrackNcLeave(); m.Result = IntPtr.Zero; return; }
                    break;
                case WM_NCMOUSELEAVE:
                    Caption.BtnMax.Hot = false; Caption.BtnMax.Pressed = false;
                    break;
                case WM_NCLBUTTONDOWN:
                case WM_NCLBUTTONDBLCLK:
                    if (m.WParam.ToInt32() == HTMAXBUTTON) { Caption.BtnMax.Pressed = true; m.Result = IntPtr.Zero; return; }
                    break;
                case WM_NCLBUTTONUP:
                    if (m.WParam.ToInt32() == HTMAXBUTTON)
                    {
                        bool pressed = Caption.BtnMax.Pressed;
                        Caption.BtnMax.Pressed = false;
                        if (pressed) ToggleMaximize();
                        m.Result = IntPtr.Zero; return;
                    }
                    break;
            }
            base.WndProc(ref m);
        }

        /// <summary>Innenbereich = ganzes Fenster ohne seitliche und untere Rahmen; die Titelleiste zeichnet das Fenster selbst.</summary>
        void CalcSize(ref Message m)
        {
            var p = (NCCALCSIZE_PARAMS)Marshal.PtrToStructure(m.LParam, typeof(NCCALCSIZE_PARAMS));
            int top = p.rgrc0.Top;
            base.WndProc(ref m);
            p = (NCCALCSIZE_PARAMS)Marshal.PtrToStructure(m.LParam, typeof(NCCALCSIZE_PARAMS));
            p.rgrc0.Top = top;
            if (IsZoomed(Handle))
            {
                // maximiert ragt das Fenster um die Rahmenbreite über den Bildschirm hinaus
                p.rgrc0.Top += GetSystemMetrics(SM_CYSIZEFRAME) + GetSystemMetrics(SM_CXPADDEDBORDER);
                // automatisch ausgeblendete Taskleiste: zwei Pixel frei lassen, sonst lässt sie sich nicht mehr einblenden
                Rectangle mon = Screen.FromRectangle(Rectangle.FromLTRB(p.rgrc0.Left, p.rgrc0.Top, p.rgrc0.Right, p.rgrc0.Bottom)).Bounds;
                if (AutoHideBar(1, mon)) p.rgrc0.Top += 2;
                if (AutoHideBar(3, mon)) p.rgrc0.Bottom -= 2;
                if (AutoHideBar(0, mon)) p.rgrc0.Left += 2;
                if (AutoHideBar(2, mon)) p.rgrc0.Right -= 2;
            }
            Marshal.StructureToPtr(p, m.LParam, false);
            m.Result = IntPtr.Zero;
        }

        int HitTest(int def, IntPtr lParam)
        {
            long lp = lParam.ToInt64();
            Point p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
            int b = IsZoomed(Handle) ? 0 : ResizeBorder;
            if (def == HTLEFT && p.Y < b * 2) return HTTOPLEFT;
            if (def == HTRIGHT && p.Y < b * 2) return HTTOPRIGHT;
            if (def != HTCLIENT) return def;
            if (p.Y < b) return p.X < b * 2 ? HTTOPLEFT : p.X >= ClientSize.Width - b * 2 ? HTTOPRIGHT : HTTOP;
            if (Caption.Visible && p.Y < Caption.Bottom)
            {
                Rectangle max = RectangleToClient(Caption.RectangleToScreen(Caption.BtnMax.Bounds));
                return max.Contains(p) ? HTMAXBUTTON : HTCAPTION;
            }
            return HTCLIENT;
        }

        void TrackNcLeave()
        {
            var t = new TRACKMOUSEEVENT();
            t.cbSize = Marshal.SizeOf(typeof(TRACKMOUSEEVENT));
            t.dwFlags = 0x00000002 | 0x00000010;   // TME_LEAVE | TME_NONCLIENT
            t.hwndTrack = Handle;
            TrackMouseEvent(ref t);
        }

        static bool AutoHideBar(int edge, Rectangle mon)
        {
            try
            {
                var d = new APPBARDATA();
                d.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
                if (((int)SHAppBarMessage(4, ref d) & 1) == 0) return false;   // ABM_GETSTATE: ABS_AUTOHIDE
                d.uEdge = edge;
                d.rc = new RECT { Left = mon.Left, Top = mon.Top, Right = mon.Right, Bottom = mon.Bottom };
                return SHAppBarMessage(0x0000000B, ref d) != IntPtr.Zero;      // ABM_GETAUTOHIDEBAREX
            }
            catch (Exception) { return false; }
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct NCCALCSIZE_PARAMS { public RECT rgrc0, rgrc1, rgrc2; public IntPtr lppos; }
        [StructLayout(LayoutKind.Sequential)] struct TRACKMOUSEEVENT { public int cbSize; public int dwFlags; public IntPtr hwndTrack; public int dwHoverTime; }
        [StructLayout(LayoutKind.Sequential)] struct APPBARDATA { public int cbSize; public IntPtr hWnd; public int uCallbackMessage; public int uEdge; public RECT rc; public IntPtr lParam; }

        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, int flags);
        [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(int msg, ref APPBARDATA data);
    }

    /// <summary>Titelleiste: Symbol, Titel, eigene Knöpfe und rechts Minimieren, Maximieren, Schließen.</summary>
    public sealed class CaptionBar : Control
    {
        readonly CaptionForm form;
        public readonly CaptionButton BtnMin, BtnMax, BtnClose;
        readonly List<CaptionButton> extra = new List<CaptionButton>();
        bool active = true, maximized;
        int titleRight;

        public CaptionBar(CaptionForm f)
        {
            form = f;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false; Dock = DockStyle.Top; Height = 32; Margin = Padding.Empty;
            BtnClose = new CaptionButton(this, CaptionButton.Close) { IsClose = true };
            BtnClose.Click += delegate { form.Close(); };
            BtnMax = new CaptionButton(this, CaptionButton.Maximize) { PassThrough = true };
            BtnMin = new CaptionButton(this, CaptionButton.Minimize);
            BtnMin.Click += delegate { form.WindowState = FormWindowState.Minimized; };
            Controls.Add(BtnClose); Controls.Add(BtnMax); Controls.Add(BtnMin);
        }

        /// <summary>Weiterer Knopf links neben Minimieren (in der Reihenfolge des Hinzufügens von links nach rechts).</summary>
        public CaptionButton AddButton(string glyph, EventHandler click)
        {
            var b = new CaptionButton(this, glyph);
            if (click != null) b.Click += click;
            extra.Add(b);
            Controls.Add(b);
            PerformLayout();
            return b;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal bool Active { get { return active; } set { if (active == value) return; active = value; Invalidate(true); } }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal bool Maximized
        {
            get { return maximized; }
            set { if (maximized == value) return; maximized = value; BtnMax.Glyph = value ? CaptionButton.Restore : CaptionButton.Maximize; BtnMax.Invalidate(); }
        }

        /// <summary>Hintergrund: Akzentfarbe, wenn sie in Windows für Titelleisten eingeschaltet ist, sonst Weiß.</summary>
        internal Color Back
        {
            get
            {
                if (active)
                {
                    Color a;
                    if (AccentOnTitleBars(out a)) return a;
                }
                return Color.White;
            }
        }

        internal Color Fore
        {
            get
            {
                if (!active) return Color.FromArgb(140, 140, 140);
                Color b = Back;
                return b.R * 0.299 + b.G * 0.587 + b.B * 0.114 < 140 ? Color.White : Color.FromArgb(30, 30, 30);
            }
        }

        static DateTime accentRead;
        static bool accentOn;
        static Color accent;
        static bool AccentOnTitleBars(out Color c)
        {
            if ((DateTime.Now - accentRead).TotalSeconds > 5)
            {
                accentRead = DateTime.Now; accentOn = false;
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                    {
                        if (k != null && Convert.ToInt32(k.GetValue("ColorPrevalence", 0)) == 1 && k.GetValue("AccentColor") is int)
                        {
                            int abgr = (int)k.GetValue("AccentColor");
                            accent = Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
                            accentOn = true;
                        }
                    }
                }
                catch (Exception) { }
            }
            c = accent;
            return accentOn;
        }

        protected override void WndProc(ref Message m)
        {
            // die freie Fläche gehört zur Titelleiste des Fensters: verschieben, Doppelklick, Systemmenü
            if (m.Msg == 0x0084) { m.Result = (IntPtr)CaptionForm.HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            if (BtnClose == null) return;   // noch im Aufbau
            int h = ClientSize.Height, w = h * 46 / 32, x = ClientSize.Width;
            foreach (CaptionButton b in new[] { BtnClose, BtnMax, BtnMin }) { x -= w; b.SetBounds(x, 0, w, h); }
            x -= h / 4;
            int ew = h * 42 / 32;
            for (int i = extra.Count - 1; i >= 0; i--) { x -= ew; extra[i].SetBounds(x, 0, ew, h); }
            titleRight = x - h / 4;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Back);
            int h = ClientSize.Height, s = Math.Max(16, h / 2), x = h / 3;
            if (form.Icon != null && form.ShowIcon)
            {
                try { using (var ic = new Icon(form.Icon, s, s)) g.DrawIcon(ic, new Rectangle(x, (h - s) / 2, s, s)); }
                catch (Exception) { }
                x += s + h / 4;
            }
            TextRenderer.DrawText(g, form.Text, Font, new Rectangle(x, 0, Math.Max(0, titleRight - x), h), Fore,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>Knopf der Titelleiste mit Symbol aus der Windows-Symbolschrift.</summary>
    public sealed class CaptionButton : Control
    {
        public const string Minimize = "", Maximize = "", Restore = "", Close = "", Settings = "", Info = "";
        readonly CaptionBar bar;
        public string Glyph;
        /// <summary>IsClose: rot beim Überfahren. PassThrough: Mausereignisse gehen an das Fenster (Maximieren mit Andocklayout).</summary>
        public bool IsClose, PassThrough;
        bool hot, pressed;

        public CaptionButton(CaptionBar bar, string glyph)
        {
            this.bar = bar; Glyph = glyph;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal bool Hot { get { return hot; } set { if (hot == value) return; hot = value; Invalidate(); } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal bool Pressed { get { return pressed; } set { if (pressed == value) return; pressed = value; Invalidate(); } }

        protected override void WndProc(ref Message m)
        {
            if (PassThrough && m.Msg == 0x0084) { m.Result = (IntPtr)CaptionForm.HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }

        protected override void OnMouseEnter(EventArgs e) { Hot = true; base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hot = false; Pressed = false; base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Pressed = true; base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { Pressed = false; base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        static string iconFamily;
        static bool iconChecked;
        static readonly Dictionary<float, Font> glyphFonts = new Dictionary<float, Font>();

        /// <summary>Windows 11: Segoe Fluent Icons, Windows 10: Segoe MDL2 Assets; fehlen beide, einfache Zeichen.</summary>
        static string IconFamily()
        {
            if (!iconChecked)
            {
                iconChecked = true;
                foreach (string n in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
                    using (var f = new Font(n, 10f)) if (string.Equals(f.Name, n, StringComparison.OrdinalIgnoreCase)) { iconFamily = n; break; }
            }
            return iconFamily;
        }

        static string Fallback(string g)
        {
            switch (g)
            {
                case Minimize: return "—";
                case Maximize: return "☐";
                case Restore: return "❐";
                case Close: return "✕";
                case Settings: return "⚙";
                case Info: return "ⓘ";
                default: return g;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Color back = bar.Back, fore = bar.Fore;
            if (Enabled && (hot || pressed))
            {
                if (IsClose) { back = pressed ? Color.FromArgb(148, 32, 22) : Color.FromArgb(196, 43, 28); fore = Color.White; }
                else back = Blend(back, bar.Fore == Color.White ? Color.White : Color.Black, pressed ? 0.20 : 0.10);
                if (!bar.Active && !IsClose) fore = Color.FromArgb(30, 30, 30);
            }
            if (!Enabled) fore = Color.FromArgb(185, 185, 185);
            g.Clear(back);
            bool big = Glyph == Settings || Glyph == Info;
            string fam = IconFamily();
            float px = (big ? 14f : 10f) * DeviceDpi / 96f;
            if (fam != null)
            {
                Font glyphFont;
                if (!glyphFonts.TryGetValue(px, out glyphFont)) glyphFonts[px] = glyphFont = new Font(fam, px, GraphicsUnit.Pixel);
                TextRenderer.DrawText(g, Glyph, glyphFont, ClientRectangle, fore,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
            else
                using (var f = new Font("Segoe UI Symbol", big ? 12f : 9f))
                    TextRenderer.DrawText(g, Fallback(Glyph), f, ClientRectangle, fore,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        static Color Blend(Color a, Color b, double t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }
    }

    /// <summary>
    /// Elemente in gleich breiten Zellen, zeilenweise umbrechend – so stehen sie auch über mehrere Zeilen bündig untereinander.
    /// Breitere Elemente belegen mehrere Zellen.
    /// </summary>
    sealed class CellFlow : Panel
    {
        /// <summary>Welche Elemente die Zellbreite bestimmen (Vorgabe: alle).</summary>
        public Func<Control, bool> Uniform = c => true;

        public CellFlow() { Margin = Padding.Empty; }

        int Arrange(int width, bool apply)
        {
            int cell = 1;
            foreach (Control c in Controls) if (Uniform(c)) cell = Math.Max(cell, c.GetPreferredSize(Size.Empty).Width + c.Margin.Horizontal);
            int x = 0, y = 0, rowH = 0;
            foreach (Control c in Controls)
            {
                Size ps = c.GetPreferredSize(Size.Empty);
                int span = Math.Max(1, (ps.Width + c.Margin.Horizontal + cell - 1) / cell);
                if (x > 0 && x + span * cell > width) { x = 0; y += rowH; rowH = 0; }
                if (apply) c.SetBounds(x + c.Margin.Left, y + c.Margin.Top, ps.Width, ps.Height);
                x += span * cell;
                rowH = Math.Max(rowH, ps.Height + c.Margin.Vertical);
            }
            return y + rowH;
        }

        public override Size GetPreferredSize(Size proposed)
        {
            int w = proposed.Width > 0 && proposed.Width < 100000 ? proposed.Width : Math.Max(Width, 100);
            return new Size(w, Arrange(w, false));
        }

        protected override void OnLayout(LayoutEventArgs e) { Arrange(ClientSize.Width, true); }
    }

    /// <summary>
    /// Eingabefelder mit Beschriftung, Hinweis und Zusatzknopf als Raster: Beschriftungen, Felder und Hinweise stehen in
    /// eigenen Spalten bündig untereinander; je nach Breite passen mehrere Felder nebeneinander.
    /// </summary>
    sealed class FieldGrid : Panel
    {
        public sealed class Field
        {
            public Label Label;
            public Control Input, Note, Extra;
            /// <summary>Wide: das Eingabefeld reicht über die Spalten von Hinweis und Zusatzknopf. Alle breiten Felder sind gleich
            /// breit; hat eines einen Zusatzknopf, steht der am rechten Ende und alle breiten Felder enden bündig davor.</summary>
            public bool Wide;
            /// <summary>Below: steht in derselben Spalte direkt unter dem vorigen Feld (Beschriftung und Kasten bündig).</summary>
            public bool Below;
        }

        readonly List<Field> fields = new List<Field>();
        /// <summary>Breiteste Beschriftung (z. B. in Fettschrift) und breitester Hinweis, damit nichts springt, wenn sich Text oder Schrift ändert.</summary>
        public Func<int> LabelWidth, NoteWidth;
        public int Gap = 16;

        public FieldGrid() { Margin = Padding.Empty; }

        public void Add(Field f)
        {
            fields.Add(f);
            foreach (Control c in new[] { f.Label, f.Input, f.Note, f.Extra }) if (c != null) Controls.Add(c);
        }

        static int W(Control c) { return c == null ? 0 : c.GetPreferredSize(Size.Empty).Width + c.Margin.Horizontal; }
        static int InW(Control c) { return c == null ? 0 : c.Width + c.Margin.Horizontal; }

        int Arrange(int width, bool apply)
        {
            int cl = LabelWidth != null ? LabelWidth() : 0, ci = 0, cn = NoteWidth != null ? NoteWidth() : 0, ce = 0, we = 0;
            foreach (Field f in fields)
            {
                cl = Math.Max(cl, W(f.Label));
                if (!f.Wide) { ci = Math.Max(ci, InW(f.Input)); cn = Math.Max(cn, W(f.Note)); ce = Math.Max(ce, W(f.Extra)); }
                else we = Math.Max(we, W(f.Extra));
            }
            ce = Math.Max(ce, we);
            int group = cl + ci + cn + ce + Gap;
            int perRow = Math.Max(1, (width + Gap) / Math.Max(1, group));
            // Zeile und Spalte je Feld: der Reihe nach, Below-Felder direkt unter dem vorigen
            int n = fields.Count, slot = 0, rows = 0;
            var row = new int[n]; var col = new int[n];
            for (int i = 0; i < n; i++)
            {
                if (fields[i].Below && i > 0) { row[i] = row[i - 1] + 1; col[i] = col[i - 1]; slot = Math.Max(slot, row[i] * perRow + col[i] + 1); }
                else { row[i] = slot / perRow; col[i] = slot % perRow; slot++; }
                rows = Math.Max(rows, row[i] + 1);
            }
            var rowH = new int[rows];
            for (int i = 0; i < n; i++)
            {
                Field f = fields[i];
                foreach (Control c in new[] { f.Label, f.Input, f.Note, f.Extra })
                    if (c != null) rowH[row[i]] = Math.Max(rowH[row[i]], (c == f.Input ? c.Height : c.GetPreferredSize(Size.Empty).Height) + c.Margin.Vertical);
            }
            var top = new int[rows + 1];
            for (int r = 0; r < rows; r++) top[r + 1] = top[r] + rowH[r];
            if (!apply) return top[rows];
            for (int i = 0; i < n; i++)
            {
                Field f = fields[i];
                int x = col[i] * group, y = top[row[i]];
                Place(f.Label, x, y, -1);
                if (f.Wide)
                {
                    Place(f.Input, x + cl, y, ci + cn + ce - we - f.Input.Margin.Horizontal);
                    if (f.Extra != null) Place(f.Extra, x + cl + ci + cn + ce - we, y, -1);
                    continue;
                }
                Place(f.Input, x + cl, y, f.Input.Width);
                if (f.Note != null) Place(f.Note, x + cl + ci, y, -1);
                if (f.Extra != null) Place(f.Extra, x + cl + ci + cn, y, -1);
            }
            return top[rows];
        }

        static void Place(Control c, int x, int y, int w)
        {
            Size ps = c.GetPreferredSize(Size.Empty);
            c.SetBounds(x + c.Margin.Left, y + c.Margin.Top, w >= 0 ? w : ps.Width, c is Label || c is ButtonBase ? ps.Height : c.Height);
        }

        public override Size GetPreferredSize(Size proposed)
        {
            int w = proposed.Width > 0 && proposed.Width < 100000 ? proposed.Width : Math.Max(Width, 100);
            return new Size(w, Arrange(w, false));
        }

        protected override void OnLayout(LayoutEventArgs e) { Arrange(ClientSize.Width, true); }
    }
}
