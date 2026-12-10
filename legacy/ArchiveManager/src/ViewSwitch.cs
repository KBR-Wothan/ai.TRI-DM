using System;
using System.Drawing;
using System.Windows.Forms;

namespace ToxArchiv
{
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
