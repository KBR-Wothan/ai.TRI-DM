using System;
using System.Drawing;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>
    /// Fenster zur Cloud-Anmeldung – für ein neues Konto (LoginNew, auch aus dem Zielassistenten) und für „Neu anmelden“
    /// (Relogin). Der Ablauf (welche Frage das Programm selbst beantwortet, wann gelöscht wird) steckt in CloudLogin; das
    /// Fenster zeigt nur die Phase: „Bitte warten …“, „Bitte im Browser anmelden …“ mit „Abbrechen“, eine Frage von rclone
    /// (Hilfetext im Original, Auswahl oder Eingabe, Geheimes verdeckt) oder den Fehler. Jeder rclone-Aufruf läuft im
    /// Hintergrund; „Abbrechen“ beendet ihn, danach räumt CloudLogin.CleanUp auf.
    /// </summary>
    public sealed class LoginForm : Form
    {
        readonly CloudLogin login;
        bool busy;             // ein rclone-Aufruf läuft
        bool cancelling;       // Abbruch angefordert: nach dem laufenden Aufruf aufräumen
        bool finished;         // Fenster darf schließen
        bool noRclone;         // nur für Bildschirmfotos: kein rclone-Aufruf

        readonly Label lblTitle = new Label(), lblWaitHead = new Label(), lblWaitText = new Label();
        readonly Label lblHint = new Label(), lblError = new Label(), lblRclone = new Label();
        readonly TextBox txtHelp = new TextBox(), txtAnswer = new TextBox();
        readonly ComboBox cbChoice = new ComboBox();
        readonly ProgressBar bar = new ProgressBar();
        readonly Panel pageWait = new Panel(), pageAsk = new Panel();
        readonly Button btnNext, btnCancel;

        /// <summary>Nach Erfolg: das angemeldete Konto (ein neues steht dann schon in konten.json).</summary>
        public Account Result;

        sealed class Choice
        {
            public string Value, Text;
            public override string ToString() { return Text; }
        }

        LoginForm(CloudLogin login)
        {
            this.login = login;
            var a = login.Account;
            Text = login.Relogin ? L.T("Neu anmelden") : L.T("Konto anmelden");
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            ClientSize = new Size(620, 400);

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill; root.ColumnCount = 1; root.RowCount = 3; root.Padding = new Padding(14, 12, 14, 10);
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            lblTitle.AutoSize = true; lblTitle.Font = new Font(Font.FontFamily, 12f, FontStyle.Bold); lblTitle.Margin = new Padding(0, 0, 0, 10);
            string prov = TargetSetup.KindText(a.Kind);
            lblTitle.Text = L.F("Anmeldung bei {0}", prov) + (string.IsNullOrEmpty(a.Name) || a.Name == prov ? "" : " – " + a.Name);
            root.Controls.Add(lblTitle, 0, 0);

            var host = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            BuildWait(); BuildAsk();
            host.Controls.Add(pageWait); host.Controls.Add(pageAsk);
            root.Controls.Add(host, 0, 1);

            var bottom = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0), WrapContents = false };
            btnCancel = UiUtil.Btn("Abbrechen", delegate { RequestCancel(); });
            btnNext = UiUtil.Btn("Weiter", delegate { SubmitAnswer(); });
            btnNext.Font = new Font(Font, FontStyle.Bold);
            bottom.Controls.Add(btnCancel); bottom.Controls.Add(btnNext);
            root.Controls.Add(bottom, 0, 2);
            Controls.Add(root);
            AcceptButton = btnNext;
            // Esc wie „Abbrechen“ (kein CancelButton: der schlösse den Dialog sofort, vor dem Aufräumen)
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { e.Handled = true; if (btnCancel.Enabled) RequestCancel(); } };

            ShowWait(false);
            Shown += delegate { if (!noRclone) Run(login.Start); };
            FormClosing += OnClosing;
        }

        void BuildWait()
        {
            pageWait.Dock = DockStyle.Fill; pageWait.AutoScroll = true;
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 3 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            lblWaitHead.AutoSize = true; lblWaitHead.Font = new Font(Font, FontStyle.Bold); lblWaitHead.Margin = new Padding(0, 10, 0, 8);
            lblWaitText.AutoSize = true; lblWaitText.MaximumSize = new Size(570, 0); lblWaitText.Margin = new Padding(0, 0, 0, 12);
            bar.Style = ProgressBarStyle.Marquee; bar.Width = 300; bar.Height = 16; bar.Margin = new Padding(0, 0, 0, 0);
            t.Controls.Add(lblWaitHead, 0, 0); t.Controls.Add(lblWaitText, 0, 1); t.Controls.Add(bar, 0, 2);
            pageWait.Controls.Add(t);
        }

        void BuildAsk()
        {
            pageAsk.Dock = DockStyle.Fill;
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lblHint.AutoSize = true; lblHint.MaximumSize = new Size(580, 0); lblHint.Margin = new Padding(0, 0, 0, 8);
            lblRclone.AutoSize = true; lblRclone.ForeColor = SystemColors.GrayText; lblRclone.Margin = new Padding(0, 0, 0, 2);
            lblRclone.Text = L.T("rclone fragt (Originaltext):");
            txtHelp.Multiline = true; txtHelp.ReadOnly = true; txtHelp.ScrollBars = ScrollBars.Vertical; txtHelp.WordWrap = true;
            txtHelp.Dock = DockStyle.Fill; txtHelp.BackColor = SystemColors.Window; txtHelp.TabStop = false; txtHelp.Margin = new Padding(0, 0, 0, 8);
            lblError.AutoSize = true; lblError.MaximumSize = new Size(580, 0); lblError.ForeColor = Color.Firebrick; lblError.Margin = new Padding(0, 0, 0, 6);
            cbChoice.DropDownStyle = ComboBoxStyle.DropDownList; cbChoice.Width = 420; cbChoice.Margin = new Padding(0, 0, 0, 4);
            txtAnswer.Width = 420; txtAnswer.Margin = new Padding(0, 0, 0, 4);
            t.Controls.Add(lblHint, 0, 0); t.Controls.Add(lblRclone, 0, 1); t.Controls.Add(txtHelp, 0, 2);
            t.Controls.Add(lblError, 0, 3); t.Controls.Add(cbChoice, 0, 4); t.Controls.Add(txtAnswer, 0, 5);
            pageAsk.Controls.Add(t);
        }

        // ---------- Einstieg ----------

        /// <summary>Meldet ein neues Konto an (Remote-Name vom Programm, Name wie eingegeben). Eigene Client-ID: clientId und
        /// clientSecret (das Geheimnis geht nur über Continue an rclone). Liefert das gespeicherte Konto oder null.</summary>
        public static Account LoginNew(IWin32Window owner, TargetKind kind, string name, string clientId, string clientSecret)
        {
            using (var f = new LoginForm(CloudLogin.New(kind, name, clientId, clientSecret)))
                return f.ShowDialog(owner) == DialogResult.OK ? f.Result : null;
        }

        /// <summary>„Neu anmelden“ für ein vorhandenes Konto (abgelaufen, entzogen, Anmeldedaten verloren). Ziele und Stände
        /// bleiben; true nach erfolgreicher Anmeldung. Abbruch löscht nie ein vorhandenes Remote.</summary>
        public static bool Relogin(IWin32Window owner, Account a)
        {
            using (var f = new LoginForm(new CloudLogin(a, true, null, null)))
                return f.ShowDialog(owner) == DialogResult.OK;
        }

        // ---------- Weiterleitung ----------

        // work (rclone) im Hintergrund, danach die neue Phase zeigen
        void Run(Action work)
        {
            busy = true;
            System.Threading.Tasks.Task.Run(() =>
            {
                Exception err = null;
                try { work(); }
                catch (Exception ex) { err = ex; }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        busy = false;
                        if (err != null) { ShowFailure(err.Message); return; }
                        Advance();
                    });
                }
                catch (InvalidOperationException) { }   // Fenster schon zerstört
            });
        }

        void Advance()
        {
            if (cancelling) { CloseAfterCleanUp(); return; }
            switch (login.Phase)
            {
                case LoginPhase.Auto:
                    ShowWait(login.OpensBrowser);
                    Run(() => login.Send(null));
                    break;
                case LoginPhase.Ask: ShowQuestion(login.Step); break;
                case LoginPhase.Done: Result = login.Account; Finish(DialogResult.OK); break;
                case LoginPhase.Failed: ShowFailure(login.Error); break;
                default: CloseAfterCleanUp(); break;
            }
        }

        void SubmitAnswer()
        {
            if (busy || login.Phase != LoginPhase.Ask || !pageAsk.Visible) return;
            string answer;
            if (cbChoice.Visible)
            {
                var c = cbChoice.SelectedItem as Choice;
                answer = c != null ? c.Value : cbChoice.Text;
            }
            else answer = txtAnswer.Text;
            answer = answer ?? "";
            ShowWait(login.AnswerOpensBrowser(answer));
            Run(() => login.Send(answer));
        }

        // Abbrechen: läuft rclone, beendet CloudLogin.Cancel den Prozess; aufgeräumt wird, sobald der Aufruf zurück ist
        void RequestCancel()
        {
            if (finished) return;
            cancelling = true;
            login.Cancel();
            if (noRclone) { Finish(DialogResult.Cancel); return; }
            if (busy) { ShowStatus(L.T("Wird abgebrochen …")); return; }
            CloseAfterCleanUp();
        }

        // neu entstandenes Remote entfernen (CloudLogin.CleanUp, R5), dann schließen
        void CloseAfterCleanUp()
        {
            if (busy || finished) return;
            if (!login.IsNew || login.Phase == LoginPhase.Done) { Finish(DialogResult.Cancel); return; }
            ShowStatus(L.T("Die angefangene Anmeldung wird entfernt …"));
            busy = true;
            System.Threading.Tasks.Task.Run(() =>
            {
                Exception err = null;
                try { login.CleanUp(); }
                catch (Exception ex) { err = ex; }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        busy = false;
                        if (err != null)
                            UiUtil.Box(this, L.T("Die angefangene Anmeldung ließ sich nicht entfernen:") + "\r\n" + err.Message, "CSS ArchiveManager", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        Finish(DialogResult.Cancel);
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        void Finish(DialogResult r)
        {
            finished = true;
            if (Modal) DialogResult = r;   // schließt den Dialog
            else Close();
        }

        // Schließen über die Titelleiste oder Alt+F4: wie „Abbrechen“ – läuft rclone oder ist ein neues Remote zu entfernen,
        // bleibt das Fenster offen, bis das erledigt ist
        void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (finished) return;
            if (!busy && (!login.IsNew || noRclone)) { finished = true; login.Cancel(); return; }
            e.Cancel = true;
            BeginInvoke((Action)RequestCancel);
        }

        // ---------- Darstellung ----------

        void ShowWait(bool browser)
        {
            lblWaitHead.Text = browser ? L.T("Bitte im Browser anmelden …") : L.T("Bitte warten …");
            lblWaitText.Text = browser
                ? L.F("Der Browser zeigt die Anmeldeseite von {0}. Nach der Anmeldung und der Freigabe für rclone geht es hier von selbst weiter.", TargetSetup.KindText(login.Account.Kind))
                  + "\r\n\r\n" + L.T("Öffnet sich kein Browser oder ist die Anmeldung dort abgebrochen, hier „Abbrechen“ wählen und es erneut versuchen.")
                : L.T("rclone bereitet die Anmeldung vor.");
            bar.Visible = true;
            pageAsk.Visible = false; pageWait.Visible = true;
            btnNext.Visible = false;
            btnCancel.Enabled = true;
        }

        void ShowStatus(string text)
        {
            lblWaitHead.Text = text;
            lblWaitText.Text = "";
            bar.Visible = true;
            pageAsk.Visible = false; pageWait.Visible = true;
            btnNext.Visible = false;
            btnCancel.Enabled = false;
        }

        void ShowFailure(string text)
        {
            lblWaitHead.Text = L.T("Die Anmeldung ist nicht gelungen.");
            lblWaitText.Text = text ?? "";
            bar.Visible = false;
            pageAsk.Visible = false; pageWait.Visible = true;
            btnNext.Visible = false;
            btnCancel.Text = L.T("Schließen");
            btnCancel.Enabled = true;
            cancelling = true;   // Schließen räumt auf (neues Remote löschen)
        }

        void ShowQuestion(ConfigStep s)
        {
            lblHint.Text = CloudLogin.Hint(s);
            txtHelp.Text = (s.Help ?? "").Trim().Replace("\r\n", "\n").Replace("\n", "\r\n");
            lblError.Text = string.IsNullOrEmpty(s.Error) ? "" : L.T("rclone meldet:") + " " + s.Error;
            lblError.Visible = lblError.Text.Length > 0;
            var choices = CloudLogin.Choices(s);
            bool choice = choices.Count > 0;
            cbChoice.Visible = choice; txtAnswer.Visible = !choice;
            if (choice)
            {
                cbChoice.DropDownStyle = s.Exclusive ? ComboBoxStyle.DropDownList : ComboBoxStyle.DropDown;
                cbChoice.Items.Clear();
                Choice sel = null;
                foreach (var kv in choices)
                {
                    var c = new Choice { Value = kv.Key, Text = kv.Value };
                    cbChoice.Items.Add(c);
                    if (sel == null && c.Value == (s.Default ?? "")) sel = c;
                }
                if (sel != null) cbChoice.SelectedItem = sel;
                else if (s.Exclusive) cbChoice.SelectedIndex = 0;
                else cbChoice.Text = s.Default ?? "";
            }
            else
            {
                bool secret = TargetSetup.IsSecret(s);
                txtAnswer.UseSystemPasswordChar = secret;
                txtAnswer.Text = secret ? "" : s.Default ?? "";
            }
            pageWait.Visible = false; pageAsk.Visible = true;
            btnNext.Visible = true; btnCancel.Enabled = true;
            if (choice) cbChoice.Focus(); else txtAnswer.Focus();
        }

        // ---------- Bildschirmfotos ----------

        /// <summary>Nur für Bildschirmfotos (--shot … ziel:login / ziel:frage): ohne rclone, im Wartezustand der
        /// Browser-Anmeldung bzw. mit einer Frage.</summary>
        internal static LoginForm ForShot(TargetKind kind, ConfigStep question)
        {
            var a = new Account { Remote = @"shot", Name = TargetSetup.KindText(kind), Kind = kind };
            var f = new LoginForm(new CloudLogin(a, false, null, null));
            f.noRclone = true;
            if (question != null) f.ShowQuestion(question);
            else f.ShowWait(true);
            return f;
        }
    }
}
