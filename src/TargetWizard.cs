using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>
    /// Assistent „Ziel hinzufügen“: Art → Ort (lokal/Netz: Ordner; Cloud: Konto, dann Ordner beim Anbieter) → Ablageart →
    /// Verbindungstest, dort „Speichern“. Speichern erst nach bestandenem Test; Result ist dann das neue Ziel (noch nicht im
    /// Auftrag – das übernimmt der Aufrufer). Den Namen vergibt der Assistent selbst (Kontoname bzw. letzter Ordnername,
    /// eindeutig im Auftrag); umbenennen lässt er sich im Auftragsfenster. Die Logik steckt in TargetSetup, NetPath und
    /// LoginForm; rclone läuft im Hintergrund. Bei der Ablageart „verschlüsselt“ folgen auf den Test die Seiten Kennwort
    /// bzw. Verbinden und Notfallblatt, gespeichert wird dort mit „Fertig“ (TargetWizardSecret.cs).
    /// </summary>
    public sealed partial class TargetWizard : Form
    {
        enum Page { Kind, Place, Account, Folder, Mode, Test, Secret, Sheet }

        readonly BackupJob job;
        /// <summary>Das neue Ziel nach „Speichern“, sonst null.</summary>
        public BackupTarget Result;
        /// <summary>Die Warteschlange des Bereichs „Sichern“: Ein neues Konto anmelden und „Neu anmelden“ gehen nicht, solange
        /// eine Sicherung läuft (BackupStatus.BackupRunning) – beide schreiben die gemeinsame rclone.conf, die die Sicherung
        /// gerade benutzt. Ordnerbaum, „Neuer Ordner“ und Verbindungstest arbeiten auf einer Kopie der Konfiguration
        /// (TargetSetup, RcloneConfig.TempCopy) und gehen auch während einer Sicherung. null = nur die Sperre anderer Prozesse.</summary>
        public BackupQueue Queue;

        // Zustand
        TargetKind kind = TargetKind.Local;
        Account account;
        string place = "";          // lokal/Netz: Pfad wie gespeichert (UNC); Cloud: Ordner beim Anbieter ("a/b")
        StoreMode mode = StoreMode.TimeTravel;
        string testedKey;           // Ziel, für das der Verbindungstest bestanden ist
        string treeFor;             // Remote, für das der Ordnerbaum aufgebaut ist
        Page page = Page.Kind;
        int pending;                // laufende Hintergrundarbeiten
        bool closeWhenIdle;
        Progress work = new Progress();
        readonly ToolTip tip = UiUtil.Tip();

        readonly Label lblHead = new Label(), lblStep = new Label();
        readonly Panel host = new Panel();
        readonly Dictionary<Page, Panel> pages = new Dictionary<Page, Panel>();
        Button btnBack, btnNext, btnCancel;

        // Art
        readonly Dictionary<TargetKind, RadioButton> rbKind = new Dictionary<TargetKind, RadioButton>();
        // Ort (lokal/Netz)
        readonly TextBox txtPath = new TextBox();
        readonly Label lblPlaceInfo = new Label(), lblPlaceSaved = new Label(), lblPlaceError = new Label();
        // Konto
        readonly Label lblAccHead = new Label(), lblNoAccount = new Label(), lblAccError = new Label(), lblGuide = new Label(), lblRcloneHint = new Label();
        readonly ListBox lstAccounts = new ListBox();
        readonly TextBox txtAccName = new TextBox(), txtClientId = new TextBox(), txtClientSecret = new TextBox();
        readonly CheckBox cbOwnClient = new CheckBox();
        readonly LinkLabel lnkGuide = new LinkLabel(), lnkShared = new LinkLabel();
        readonly TableLayoutPanel pnlClient = new TableLayoutPanel();
        Button btnLogin;
        // Ordner beim Anbieter
        readonly Label lblFolderHead = new Label(), lblFolderSel = new Label(), lblFolderError = new Label();
        readonly TreeView tree = new TreeView();
        Button btnNewFolder, btnRefresh, btnRelogin;
        // Ablageart
        readonly RadioButton rbTime = new RadioButton(), rbMirror = new RadioButton(), rbEncrypted = new RadioButton();
        readonly Label lblMirrorWarn = new Label(), lblMirrorTip = new Label();
        // Verbindungstest (letzter Schritt, dort „Speichern“)
        readonly Label lblTestTarget = new Label(), lblTestState = new Label(), lblTestDetail = new Label();
        readonly Label lblSummary = new Label(), lblReadable = new Label(), lblSaveError = new Label();
        readonly ProgressBar testBar = new ProgressBar();
        Button btnRetest;

        const int TextWidth = 640;

        public TargetWizard(BackupJob job)
        {
            this.job = job ?? new BackupJob();
            Text = L.T("Ziel hinzufügen");
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            ClientSize = new Size(700, 560);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(14, 10, 14, 10) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var head = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, 8) };
            lblHead.AutoSize = true; lblHead.Font = new Font(Font.FontFamily, 12f, FontStyle.Bold); lblHead.Margin = new Padding(0);
            lblStep.AutoSize = true; lblStep.ForeColor = SystemColors.GrayText; lblStep.Margin = new Padding(1, 2, 0, 0);
            head.Controls.Add(lblHead); head.Controls.Add(lblStep);
            root.Controls.Add(head, 0, 0);

            host.Dock = DockStyle.Fill; host.Margin = Padding.Empty;
            root.Controls.Add(host, 0, 1);
            BuildKind(); BuildPlace(); BuildAccount(); BuildFolder(); BuildMode(); BuildTest(); BuildSecret(); BuildSheet();
            foreach (var p in pages.Values) { p.Dock = DockStyle.Fill; p.Visible = false; p.AutoScroll = true; host.Controls.Add(p); }

            var bottom = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
            btnCancel = UiUtil.Btn("Abbrechen", delegate { Close(); });
            btnNext = UiUtil.Btn("Weiter >", delegate { Next(); });
            btnNext.Font = new Font(Font, FontStyle.Bold);
            btnBack = UiUtil.Btn("< Zurück", delegate { Back(); });
            bottom.Controls.Add(btnCancel); bottom.Controls.Add(btnNext); bottom.Controls.Add(btnBack);
            root.Controls.Add(bottom, 0, 2);
            Controls.Add(root);
            AcceptButton = btnNext;
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { e.Handled = true; Close(); } };
            FormClosing += OnClosing;

            GoTo(Page.Kind);
        }

        // ---------- Seiten aufbauen ----------

        Panel NewPage(Page p, out TableLayoutPanel t)
        {
            var panel = new Panel();
            t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Dock = DockStyle.Top };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            panel.Controls.Add(t);
            pages[p] = panel;
            return panel;
        }

        static Label Txt(Label l, string text, bool gray = false, int top = 0, int bottom = 6)
        {
            l.AutoSize = true; l.MaximumSize = new Size(TextWidth, 0); l.Margin = new Padding(0, top, 0, bottom);
            if (text != null) l.Text = text;
            if (gray) l.ForeColor = SystemColors.GrayText;
            return l;
        }

        static Label Error(Label l)
        {
            Txt(l, "", false, 4, 4);
            l.ForeColor = Color.Firebrick;
            return l;
        }

        void BuildKind()
        {
            NewPage(Page.Kind, out var t);
            var info = new[]
            {
                new { K = TargetKind.Local, D = L.T("Eine Festplatte, ein USB-Laufwerk oder ein Ordner auf diesem Rechner.") },
                new { K = TargetKind.Network, D = L.T("Eine Freigabe im Netz (NAS, Server) – als UNC-Pfad oder verbundenes Laufwerk.") },
                new { K = TargetKind.Dropbox, D = L.T("Anmeldung im Browser, dann einen Ordner in der Dropbox wählen.") },
                new { K = TargetKind.OneDrive, D = L.T("Privat oder geschäftlich: Anmeldung im Browser, dann einen Ordner wählen.") },
                new { K = TargetKind.GoogleDrive, D = L.T("Anmeldung im Browser, dann einen Ordner wählen. Eine eigene Client-ID wird dringend empfohlen.") },
            };
            foreach (var i in info)
            {
                var rb = new RadioButton { AutoSize = true, Text = TargetSetup.KindText(i.K), Margin = new Padding(0, 6, 0, 0) };
                rb.Font = new Font(Font, FontStyle.Bold);
                rb.Checked = i.K == kind;
                rbKind[i.K] = rb;
                t.Controls.Add(rb);
                var d = Txt(new Label(), i.D, true, 0, 4);
                d.Margin = new Padding(18, 0, 0, 4);
                t.Controls.Add(d);
            }
        }

        void BuildPlace()
        {
            NewPage(Page.Place, out var t);
            t.Controls.Add(UiUtil.Lbl("Ordner:"));
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
            txtPath.Width = 520; txtPath.Margin = new Padding(0, 4, 6, 3);
            txtPath.TextChanged += delegate { ShowSaved(); };
            var browse = UiUtil.Btn("Durchsuchen …", delegate { Browse(); });
            row.Controls.Add(txtPath); row.Controls.Add(browse);
            t.Controls.Add(row);
            t.Controls.Add(Txt(lblPlaceInfo, "", true));
            t.Controls.Add(Txt(lblPlaceSaved, ""));
            t.Controls.Add(Error(lblPlaceError));
        }

        void BuildAccount()
        {
            NewPage(Page.Account, out var t);
            t.Controls.Add(Txt(lblAccHead, ""));
            lstAccounts.Width = 420; lstAccounts.Height = 80; lstAccounts.IntegralHeight = false; lstAccounts.Margin = new Padding(0, 0, 0, 4);
            lstAccounts.DoubleClick += delegate { if (lstAccounts.SelectedItem != null) Next(); };
            t.Controls.Add(lstAccounts);
            t.Controls.Add(Txt(lblNoAccount, "", true));

            var g = new GroupBox { Text = L.T("Neues Konto anmelden"), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0, 6, 0, 0), Padding = new Padding(8, 4, 8, 6) };
            var gt = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Dock = DockStyle.Top };
            var nameRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            var lName = UiUtil.Lbl("Name des Kontos:"); lName.Margin = new Padding(0, 7, 6, 3);
            txtAccName.Width = 220; txtAccName.Margin = new Padding(0, 4, 0, 3);
            UiUtil.Hint(tip, txtAccName, "Unter diesem Namen erscheint das Konto in der Liste „Verbundene Konten“ und bei weiteren Zielen.");
            nameRow.Controls.Add(lName); nameRow.Controls.Add(txtAccName);
            gt.Controls.Add(nameRow);

            Txt(lblGuide, "", false, 6, 2);
            gt.Controls.Add(lblGuide);
            lnkGuide.AutoSize = true; lnkGuide.Margin = new Padding(0, 0, 0, 6);
            lnkGuide.Text = L.T("Ausführliche Anleitung (englisch):") + " " + TargetSetup.GoogleGuideUrl;
            lnkGuide.LinkArea = new LinkArea(lnkGuide.Text.Length - TargetSetup.GoogleGuideUrl.Length, TargetSetup.GoogleGuideUrl.Length);
            lnkGuide.LinkClicked += delegate { OpenUrl(TargetSetup.GoogleGuideUrl); };
            gt.Controls.Add(lnkGuide);

            cbOwnClient.AutoSize = true; cbOwnClient.Text = L.T("Erweitert: eigene Client-ID verwenden"); cbOwnClient.Margin = new Padding(0, 6, 0, 2);
            cbOwnClient.CheckedChanged += delegate { pnlClient.Visible = cbOwnClient.Checked || kind == TargetKind.GoogleDrive; ShowRcloneHint(); };
            UiUtil.Hint(tip, cbOwnClient, "Nur nötig, wenn Sie beim Anbieter eine eigene App angelegt haben. Sonst meldet sich rclone mit seiner eingebauten Kennung an.");
            gt.Controls.Add(cbOwnClient);

            pnlClient.AutoSize = true; pnlClient.AutoSizeMode = AutoSizeMode.GrowAndShrink; pnlClient.ColumnCount = 2; pnlClient.Margin = new Padding(0, 0, 0, 2);
            pnlClient.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pnlClient.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            txtClientId.Width = 420; txtClientId.Margin = new Padding(0, 4, 0, 3);
            txtClientSecret.Width = 420; txtClientSecret.Margin = new Padding(0, 4, 0, 3); txtClientSecret.UseSystemPasswordChar = true;
            var lId = UiUtil.Lbl("Client-ID:"); lId.Margin = new Padding(0, 7, 6, 3);
            var lSecret = UiUtil.Lbl("Client-Geheimnis:"); lSecret.Margin = new Padding(0, 7, 6, 3);
            UiUtil.Hint(tip, txtClientSecret, "Wird nur verschlüsselt gespeichert und nie auf einer Kommandozeile übergeben.");
            pnlClient.Controls.Add(lId, 0, 0); pnlClient.Controls.Add(txtClientId, 1, 0);
            pnlClient.Controls.Add(lSecret, 0, 1); pnlClient.Controls.Add(txtClientSecret, 1, 1);
            gt.Controls.Add(pnlClient);

            // warum der Anbieter im Browser nach „rclone“ fragt (Rückmeldungen 1.8.0, Punkt 1)
            Txt(lblRcloneHint, "", true, 6, 2);
            gt.Controls.Add(lblRcloneHint);

            var btnRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
            btnLogin = UiUtil.Btn("Anmelden …", delegate { Login(false); });
            btnLogin.Margin = new Padding(0, 3, 12, 3);
            lnkShared.AutoSize = true; lnkShared.Margin = new Padding(0, 8, 0, 0);
            lnkShared.Text = L.T("Trotzdem ohne eigene Client-ID weiter …");
            lnkShared.LinkClicked += delegate { Login(true); };
            btnRow.Controls.Add(btnLogin); btnRow.Controls.Add(lnkShared);
            gt.Controls.Add(btnRow);
            g.Controls.Add(gt);
            t.Controls.Add(g);
            t.Controls.Add(Error(lblAccError));
        }

        void BuildFolder()
        {
            NewPage(Page.Folder, out var t);
            t.Controls.Add(Txt(lblFolderHead, ""));
            tree.Width = 640; tree.Height = 260; tree.HideSelection = false; tree.Margin = new Padding(0, 0, 0, 4);
            tree.BeforeExpand += (s, e) => LoadChildren(e.Node);
            tree.AfterSelect += delegate { ShowFolderSel(); };
            t.Controls.Add(tree);
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
            btnNewFolder = UiUtil.Btn("Neuer Ordner …", delegate { NewFolder(); });
            btnNewFolder.Margin = new Padding(0, 3, 6, 3);
            btnRefresh = UiUtil.Btn("Aktualisieren", delegate { BuildTree(true); });
            btnRelogin = UiUtil.Btn("Neu anmelden …", delegate
            {
                if (account == null) return;
                if (BackupStatus.BackupRunning(Queue)) { ShowLoginBlocked("Neu anmelden"); return; }
                if (LoginForm.Relogin(this, account)) BuildTree(true);
            });
            btnRelogin.Visible = false;
            row.Controls.Add(btnNewFolder); row.Controls.Add(btnRefresh); row.Controls.Add(btnRelogin);
            t.Controls.Add(row);
            t.Controls.Add(Txt(lblFolderSel, ""));
            t.Controls.Add(Error(lblFolderError));
        }

        void BuildMode()
        {
            NewPage(Page.Mode, out var t);
            rbTime.AutoSize = true; rbTime.Text = L.T("Mit Zeitreise (empfohlen)"); rbTime.Font = new Font(Font, FontStyle.Bold); rbTime.Checked = true; rbTime.Margin = new Padding(0, 6, 0, 0);
            rbMirror.AutoSize = true; rbMirror.Text = L.T("Spiegel"); rbMirror.Font = new Font(Font, FontStyle.Bold); rbMirror.Margin = new Padding(0, 10, 0, 0);
            rbEncrypted.AutoSize = true; rbEncrypted.Text = L.T("Verschlüsselt"); rbEncrypted.Font = new Font(Font, FontStyle.Bold); rbEncrypted.Margin = new Padding(0, 10, 0, 0);
            rbTime.CheckedChanged += delegate { ShowModeHints(); };
            rbEncrypted.CheckedChanged += delegate { ShowModeHints(); };
            t.Controls.Add(rbTime);
            var d1 = Txt(new Label(), L.T("Am Ziel liegt immer der aktuelle Stand unter „aktuell“. Geänderte und gelöschte Dateien bleiben unter „versionen“ erhalten – auch ältere Fassungen lassen sich zurückholen."), true);
            d1.Margin = new Padding(18, 0, 0, 4);
            t.Controls.Add(d1);
            t.Controls.Add(rbMirror);
            var d2 = Txt(new Label(), L.T("Eine genaue Lesekopie: Jede Quelle liegt als Ordner direkt im Zielordner. Was in der Quelle gelöscht wird, wird auch am Ziel gelöscht; ältere Fassungen gibt es nicht."), true);
            d2.Margin = new Padding(18, 0, 0, 4);
            t.Controls.Add(d2);
            t.Controls.Add(rbEncrypted);
            var d3 = Txt(new Label(), L.T("Am Ziel ist nichts lesbar – weder Inhalte noch Namen. Zurück kommt man vorerst nur mit dem Notfallblatt und dem Programm restic."), true);
            d3.Margin = new Padding(18, 0, 0, 4);
            t.Controls.Add(d3);
            Txt(lblMirrorWarn, "⚠ " + L.T("Ein Spiegel ist keine Sicherung: Was in der Quelle gelöscht oder beschädigt wird, ist nach dem nächsten Lauf auch im Spiegel so."), false, 12, 6);
            lblMirrorWarn.ForeColor = Color.FromArgb(160, 80, 0);
            t.Controls.Add(lblMirrorWarn);
            Txt(lblMirrorTip, L.T("Tipp:") + " " + L.T("Den Ordner beim Anbieter nur mit Leserechten teilen.") + " " + L.T("Das Programm kann das Nur-Lesen am Ziel nicht erzwingen."), false, 0, 6);
            t.Controls.Add(lblMirrorTip);
        }

        void BuildTest()
        {
            NewPage(Page.Test, out var t);
            t.Controls.Add(Txt(lblTestTarget, "", false, 0, 2));
            t.Controls.Add(Txt(lblSummary, "", false, 0, 6));
            Txt(lblReadable, "ⓘ " + L.T("Der Anbieter kann die Dateien lesen. Für vertrauliche Daten die Ablageart ‚Verschlüsselt‘ wählen."), false, 0, 8);
            lblReadable.ForeColor = Color.FromArgb(0, 84, 153);
            t.Controls.Add(lblReadable);
            t.Controls.Add(Txt(new Label(), L.T("Der Test legt den Zielordner an, falls er fehlt, schreibt eine kleine Testdatei, liest sie zurück und löscht sie wieder. Sonst ändert er am Ziel nichts."), true, 0, 12));
            lblTestState.Font = new Font(Font, FontStyle.Bold);
            t.Controls.Add(Txt(lblTestState, ""));
            t.Controls.Add(Txt(lblTestDetail, ""));
            testBar.Style = ProgressBarStyle.Marquee; testBar.Width = 300; testBar.Height = 16; testBar.Margin = new Padding(0, 4, 0, 8);
            t.Controls.Add(testBar);
            btnRetest = UiUtil.Btn("Erneut testen", delegate { RunTest(); });
            btnRetest.Margin = new Padding(0, 3, 0, 3);
            t.Controls.Add(btnRetest);
            t.Controls.Add(Error(lblSaveError));
        }

        // ---------- Navigation ----------

        List<Page> Sequence()
        {
            if (purpose != Purpose.AddTarget) return PurposeSequence();   // Einstiege des Auftragsfensters (TargetWizardModes.cs)
            var seq = TargetSetup.IsCloud(kind)
                ? new List<Page> { Page.Kind, Page.Account, Page.Folder, Page.Mode, Page.Test }
                : new List<Page> { Page.Kind, Page.Place, Page.Mode, Page.Test };
            // verschlüsselt: Kennwort bzw. Verbinden (nur wenn nötig), dann Notfallblatt
            if (Encrypting())
            {
                if (secretStep != SecretStep.None) seq.Add(Page.Secret);
                seq.Add(Page.Sheet);
            }
            return seq;
        }

        // Auf der Seite „Ablageart“ zählt die gerade gewählte, danach die übernommene
        bool Encrypting()
        {
            return page == Page.Mode ? rbEncrypted.Checked : mode == StoreMode.Encrypted;
        }

        void ShowStep()
        {
            var seq = Sequence();
            lblStep.Text = L.F("Schritt {0} von {1}", seq.IndexOf(page) + 1, seq.Count);
        }

        void GoTo(Page p)
        {
            // Kennwörter und Client-Geheimnis nicht länger als nötig in den Feldern halten
            if (page == Page.Secret && p != Page.Secret) ClearSecretBoxes();
            if (page == Page.Account && p != Page.Account) txtClientSecret.Text = "";
            if (page == Page.Sheet && p != Page.Sheet) ResetSheet();   // zurück: das Blatt gilt für die Angaben von eben
            page = p;
            foreach (var kv in pages) kv.Value.Visible = kv.Key == p;
            ShowStep();
            btnBack.Enabled = p != Page.Kind;
            btnNext.Text = p == Page.Sheet ? L.T("Fertig") : p == Page.Test && mode != StoreMode.Encrypted ? L.T("Speichern") : L.T("Weiter >");
            if (purpose != Purpose.AddTarget && Sequence().IndexOf(p) == Sequence().Count - 1) btnNext.Text = L.T("Fertig");
            switch (p)
            {
                case Page.Kind: lblHead.Text = L.T("Welche Art von Ziel?"); break;
                case Page.Place: EnterPlace(); break;
                case Page.Account: EnterAccount(); break;
                case Page.Folder: EnterFolder(); break;
                case Page.Mode: lblHead.Text = L.T("Wie soll am Ziel abgelegt werden?"); ShowModeHints(); break;
                case Page.Test: EnterTest(); break;
                case Page.Secret: EnterSecret(); break;
                case Page.Sheet: EnterSheet(); break;
            }
            UpdateNext();
        }

        void UpdateNext()
        {
            bool idle = pending == 0;
            btnBack.Enabled = Sequence().IndexOf(page) > 0 && idle;
            switch (page)
            {
                case Page.Account: btnNext.Enabled = idle && lstAccounts.SelectedItem != null; break;
                case Page.Folder: btnNext.Enabled = idle && tree.SelectedNode != null && tree.SelectedNode.Tag is string s && s.Length > 0; break;
                case Page.Test: btnNext.Enabled = idle && testedKey == Key(); break;
                case Page.Secret: btnNext.Enabled = idle && secretStep != SecretStep.Blocked; break;
                default: btnNext.Enabled = idle; break;
            }
        }

        void Next()
        {
            if (!btnNext.Enabled) return;
            switch (page)
            {
                case Page.Kind:
                    foreach (var kv in rbKind)
                        if (kv.Value.Checked && kv.Key != kind)
                        {
                            kind = kv.Key; account = null; place = ""; testedKey = null; txtPath.Text = "";
                        }
                    break;
                case Page.Place:
                    if (!TakePlace()) return;
                    break;
                case Page.Account:
                    var a = lstAccounts.SelectedItem as AccountItem;
                    if (a == null) return;
                    if (account == null || !string.Equals(account.Remote, a.Account.Remote, StringComparison.OrdinalIgnoreCase)) { account = a.Account; place = ""; }
                    break;
                case Page.Folder:
                    place = tree.SelectedNode?.Tag as string ?? "";
                    if (place.Length == 0) return;
                    if (TargetSetup.InJob(job, Current())) { lblFolderError.Text = L.T("Dieses Ziel gehört schon zu diesem Auftrag."); return; }
                    break;
                case Page.Mode:
                    mode = rbMirror.Checked ? StoreMode.Mirror : rbEncrypted.Checked ? StoreMode.Encrypted : StoreMode.TimeTravel;
                    break;
                case Page.Test:
                    if (mode != StoreMode.Encrypted) { Save(); return; }
                    break;
                case Page.Secret:
                    if (!TakeSecret()) return;   // Verbinden: geht nach dem Öffnen im Hintergrund selbst weiter
                    break;
                case Page.Sheet:
                    if (purpose == Purpose.Sheet) { FinishPurpose(); return; }
                    Save();
                    return;
            }
            var seq = Sequence();
            int i = seq.IndexOf(page);
            if (i >= 0 && i + 1 < seq.Count) GoTo(seq[i + 1]);
            else if (purpose != Purpose.AddTarget) FinishPurpose();
        }

        void Back()
        {
            var seq = Sequence();
            int i = seq.IndexOf(page);
            if (i > 0) GoTo(seq[i - 1]);
        }

        // ---------- Ort (lokal/Netz) ----------

        void EnterPlace()
        {
            bool net = kind == TargetKind.Network;
            lblHead.Text = net ? L.T("Welche Freigabe im Netz?") : L.T("Welcher Ordner?");
            lblPlaceInfo.Text = net
                ? L.T("Einen UNC-Pfad eintippen (z. B. \\\\nas\\sicherung) oder einen Ordner auf einem Netzlaufwerk wählen. Ein Laufwerksbuchstabe wird als UNC-Pfad gespeichert, weil er nicht immer verbunden ist.")
                : L.T("Ein Ordner auf einer Festplatte oder einem USB-Laufwerk. Fehlt er, legt ihn der Verbindungstest an.");
            lblPlaceError.Text = "";
            if (txtPath.Text.Length == 0 && place.Length > 0) txtPath.Text = place;
            ShowSaved();
            txtPath.Focus();
        }

        void Browse()
        {
            using (var d = new FolderBrowserDialog())
            {
                d.Description = L.T("Zielordner wählen");
                d.UseDescriptionForTitle = true;
                d.ShowNewFolderButton = true;
                string cur = txtPath.Text.Trim();
                try { if (cur.Length > 0 && Directory.Exists(cur)) d.SelectedPath = cur; } catch (Exception) { }
                if (d.ShowDialog(this) == DialogResult.OK) txtPath.Text = d.SelectedPath;
            }
        }

        void ShowSaved()
        {
            string w = TargetSetup.LocalPlace(txtPath.Text, out _);
            lblPlaceError.Text = "";
            lblPlaceSaved.Text = w != null && !string.Equals(w, txtPath.Text.Trim().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                ? L.F("Gespeichert wird: {0}", w) : "";
        }

        bool TakePlace()
        {
            string w = TargetSetup.LocalPlace(txtPath.Text, out var k);
            if (w == null)
            {
                lblPlaceError.Text = L.T("Bitte einen vollständigen Pfad eingeben, z. B. E:\\Sicherung oder \\\\nas\\sicherung.");
                return false;
            }
            if (TargetSetup.InJob(job, new BackupTarget { Kind = k, Path = w })) { lblPlaceError.Text = L.T("Dieses Ziel gehört schon zu diesem Auftrag."); return false; }
            kind = k;            // die Art folgt dem Pfad: ein Netzlaufwerk ist ein Netzziel
            place = w;
            rbKind[k].Checked = true;
            return true;
        }

        // ---------- Konto ----------

        sealed class AccountItem
        {
            public Account Account;
            public override string ToString() { return Account.Name; }
        }

        void EnterAccount()
        {
            string prov = TargetSetup.KindText(kind);
            lblHead.Text = L.F("Mit welchem Konto bei {0}?", prov);
            lblAccHead.Text = L.T("Vorhandenes Konto wählen oder ein neues anmelden.");
            bool google = kind == TargetKind.GoogleDrive;
            cbOwnClient.Visible = !google;
            if (google) cbOwnClient.Checked = false;
            pnlClient.Visible = google || cbOwnClient.Checked;
            lblGuide.Visible = lnkGuide.Visible = lnkShared.Visible = google;
            lblGuide.Text = google ? TargetSetup.GoogleGuide() : "";
            lblAccError.Text = "";
            ShowRcloneHint();
            FillAccounts(account != null ? account.Remote : null);
        }

        // Nur Dropbox und OneDrive mit der eingebauten Kennung: Dann fragt der Anbieter im Browser nach „rclone“. Mit eigener
        // Client-ID nennt er den Namen der eigenen App; Google Drive bleibt unverändert (Rückmeldungen 1.8.0, Punkt 7).
        void ShowRcloneHint()
        {
            bool show = (kind == TargetKind.Dropbox || kind == TargetKind.OneDrive) && !cbOwnClient.Checked;
            lblRcloneHint.Visible = show;
            lblRcloneHint.Text = show ? "ⓘ " + TargetSetup.RcloneHint(kind) : "";
        }

        void FillAccounts(string select)
        {
            lstAccounts.Items.Clear();
            List<Account> all;
            try { all = AccountStore.Load(); }
            catch (Exception ex) { all = new List<Account>(); lblAccError.Text = L.T("Die Kontenliste ist nicht lesbar:") + " " + ex.Message; }
            foreach (var a in all)
                if (a.Kind == kind)
                {
                    int i = lstAccounts.Items.Add(new AccountItem { Account = a });
                    if (select != null && string.Equals(a.Remote, select, StringComparison.OrdinalIgnoreCase)) lstAccounts.SelectedIndex = i;
                }
            if (lstAccounts.SelectedIndex < 0 && lstAccounts.Items.Count == 1) lstAccounts.SelectedIndex = 0;
            lstAccounts.Visible = lstAccounts.Items.Count > 0;
            lblNoAccount.Text = lstAccounts.Items.Count > 0 ? "" : L.F("Noch kein Konto bei {0} verbunden.", TargetSetup.KindText(kind));
            lblNoAccount.Visible = lblNoAccount.Text.Length > 0;
            txtAccName.Text = TargetSetup.AccountName(kind, all);
            lstAccounts.SelectedIndexChanged -= AccountChanged;
            lstAccounts.SelectedIndexChanged += AccountChanged;
            UpdateNext();
        }

        void AccountChanged(object sender, EventArgs e) { UpdateNext(); }

        // Anmelden schreibt die gemeinsame rclone.conf: nicht, solange eine Sicherung läuft – mit Grund und Ausweg
        void ShowLoginBlocked(string caption)
        {
            BackupView.ShowLoginBlocked(this, caption, L.T("Ihre Eingaben bleiben erhalten. Ziele mit einem schon verbundenen Konto, lokale Ziele und Netzlaufwerke lassen sich auch jetzt einrichten."));
        }

        void Login(bool shared)
        {
            lblAccError.Text = "";
            if (BackupStatus.BackupRunning(Queue)) { ShowLoginBlocked("Anmelden"); return; }
            string name = txtAccName.Text.Trim();
            if (name.Length == 0) { lblAccError.Text = L.T("Bitte einen Namen für das Konto eingeben."); return; }
            string id = null, secret = null;
            if (!shared && (kind == TargetKind.GoogleDrive || cbOwnClient.Checked))
            {
                id = txtClientId.Text.Trim();
                secret = txtClientSecret.Text.Trim();
                if (id.Length == 0)
                {
                    lblAccError.Text = kind == TargetKind.GoogleDrive
                        ? L.T("Bitte die eigene Client-ID eintragen – oder „Trotzdem ohne eigene Client-ID weiter …“ wählen.")
                        : L.T("Bitte die eigene Client-ID eintragen oder „Erweitert“ ausschalten.");
                    return;
                }
            }
            Account a;
            try { a = LoginForm.LoginNew(this, kind, name, id, secret); }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException)
            {
                lblAccError.Text = L.T("Die Kontenliste ist nicht lesbar:") + " " + ex.Message;   // konten.json für den neuen Remote-Namen
                return;
            }
            if (a == null) return;
            txtClientSecret.Text = "";
            FillAccounts(a.Remote);
        }

        // ---------- Ordner beim Anbieter ----------

        BackupTarget AccountRoot()
        {
            return new BackupTarget { Kind = kind, Remote = account.Remote, Path = "", Name = account.Name };
        }

        void EnterFolder()
        {
            lblHead.Text = L.F("Welcher Ordner bei {0}?", TargetSetup.KindText(kind));
            lblFolderHead.Text = L.F("Konto „{0}“: einen Ordner wählen oder mit „Neuer Ordner …“ anlegen. Der Ordner sollte nur für diese Sicherung da sein.", account.Name);
            lblFolderError.Text = "";
            if (treeFor != account.Remote) BuildTree(false);
            ShowFolderSel();
        }

        void BuildTree(bool keepSelection)
        {
            string sel = keepSelection ? tree.SelectedNode?.Tag as string : place;
            treeFor = account.Remote;
            tree.Nodes.Clear();
            loading.Clear();
            lblFolderError.Text = "";
            btnRelogin.Visible = false;
            var root = new TreeNode("/  (" + account.Name + ")") { Tag = "" };
            root.Nodes.Add(Loading());
            tree.Nodes.Add(root);
            tree.SelectedNode = root;
            pendingSelect = sel;
            root.Expand();
        }

        string pendingSelect;   // nach dem Laden wieder auswählen (Pfad mit '/')

        static TreeNode Loading()
        {
            return new TreeNode(L.T("Wird geladen …")) { Tag = null, ForeColor = SystemColors.GrayText };
        }

        readonly HashSet<TreeNode> loading = new HashSet<TreeNode>();

        void LoadChildren(TreeNode node)
        {
            if (node.Nodes.Count != 1 || node.Nodes[0].Tag != null) return;   // schon geladen
            if (!loading.Add(node)) return;                                     // lädt gerade
            string rel = node.Tag as string ?? "";
            var t = AccountRoot();
            var p = work;
            // auch während einer Sicherung: TargetSetup arbeitet auf einer Kopie der Konfiguration
            Background(() => TargetSetup.Folders(t, rel, p), (list, err) =>
            {
                loading.Remove(node);
                if (node.TreeView == null) return;   // Baum inzwischen neu aufgebaut
                if (err != null)
                {
                    node.Nodes.Clear();
                    var n = new TreeNode(L.T("(nicht lesbar)")) { Tag = null, ForeColor = SystemColors.GrayText };
                    node.Nodes.Add(n);
                    lblFolderError.Text = Message(err);
                    btnRelogin.Visible = !(err is OperationCanceledException);
                    return;
                }
                FillChildren(node, list);
                SelectPending(node);
            });
        }

        // Die Unterordner von node nach der Liste des Anbieters; schon vorhandene Knoten (samt aufgeklappter Zweige) bleiben.
        void FillChildren(TreeNode node, List<string> names)
        {
            string rel = node.Tag as string ?? "";
            var old = new Dictionary<string, TreeNode>(StringComparer.Ordinal);
            foreach (TreeNode c in node.Nodes) if (c.Tag is string s) old[s] = c;
            node.Nodes.Clear();
            foreach (string name in names)
            {
                string tag = rel.Length == 0 ? name : rel + "/" + name;
                if (!old.TryGetValue(tag, out var c))
                {
                    c = new TreeNode(name) { Tag = tag };
                    c.Nodes.Add(Loading());
                }
                node.Nodes.Add(c);
            }
        }

        // Ein früher gewählter Ordner: die Zweige auf dem Weg dorthin aufklappen
        void SelectPending(TreeNode loaded)
        {
            if (string.IsNullOrEmpty(pendingSelect)) return;
            foreach (TreeNode c in loaded.Nodes)
            {
                string tag = c.Tag as string;
                if (tag == null) continue;
                if (string.Equals(tag, pendingSelect, StringComparison.OrdinalIgnoreCase)) { tree.SelectedNode = c; pendingSelect = null; return; }
                if (pendingSelect.StartsWith(tag + "/", StringComparison.OrdinalIgnoreCase)) { c.Expand(); return; }
            }
        }

        void ShowFolderSel()
        {
            string rel = tree.SelectedNode?.Tag as string;
            lblFolderSel.Text = rel == null ? "" : rel.Length == 0 ? L.T("Bitte einen Ordner unterhalb der obersten Ebene wählen.") : L.F("Gewählter Ordner: /{0}", rel);
            lblFolderError.Text = "";
            UpdateNext();
        }

        void NewFolder()
        {
            var node = tree.SelectedNode;
            string parent = node?.Tag as string;
            if (parent == null) return;
            // Name prüfen (Zeichen, reservierte Namen, Länge); bei einem Fehler erneut fragen, der Name bleibt stehen
            string name = "", err = null;
            while (true)
            {
                name = Ask(L.T("Neuer Ordner"), L.F("Name des neuen Ordners in /{0}:", parent), name, err);
                if (name == null) return;
                err = TargetSetup.FolderNameError(name);
                if (err == null) break;
            }
            name = name.Trim();
            var t = AccountRoot();
            var p = work;
            lblFolderError.Text = "";
            // Erst die Unterordner beim Anbieter lesen: einen vorhandenen Namen nicht noch einmal „anlegen“; danach den echten
            // Stand zeigen statt einen Knoten anzuhängen
            string created = null;
            bool existed = false;
            Background(() => TargetSetup.NewFolder(t, parent, name, p, out created, out existed), (list, ex) =>
            {
                if (ex != null) { lblFolderError.Text = Message(ex); return; }
                if (node.TreeView == null) return;   // Baum inzwischen neu aufgebaut
                loading.Remove(node);
                FillChildren(node, list);
                node.Expand();
                string tag = parent.Length == 0 ? created : parent + "/" + created;
                foreach (TreeNode c in node.Nodes)
                    if (c.Tag as string == tag) { tree.SelectedNode = c; break; }
                if (existed) lblFolderError.Text = L.F("Einen Ordner „{0}“ gibt es hier schon – er ist jetzt ausgewählt.", created);
            });
        }

        // kleines Eingabefenster; error: Hinweis zum zuletzt eingegebenen Wert (rot)
        string Ask(string title, string label, string value, string error = null)
        {
            using (var f = new Form())
            {
                f.Text = title; f.Font = Font; f.AutoScaleMode = AutoScaleMode.Dpi; f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MaximizeBox = false; f.MinimizeBox = false; f.ShowInTaskbar = false;
                f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(12) };
                var l = Txt(new Label(), label);
                var box = new TextBox { Width = 360, Text = value, Margin = new Padding(0, 0, 0, 8) };
                var row = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
                var cancel = UiUtil.Btn("Abbrechen", null); cancel.DialogResult = DialogResult.Cancel;
                var ok = UiUtil.Btn("OK", null); ok.DialogResult = DialogResult.OK;
                row.Controls.Add(cancel); row.Controls.Add(ok);
                t.Controls.Add(l); t.Controls.Add(box);
                if (!string.IsNullOrEmpty(error))
                {
                    var e = Error(new Label());
                    e.MaximumSize = new Size(360, 0);
                    e.Margin = new Padding(0, 0, 0, 8);
                    e.Text = error;
                    t.Controls.Add(e);
                }
                t.Controls.Add(row);
                f.Controls.Add(t);
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(this) == DialogResult.OK ? box.Text : null;
            }
        }

        // ---------- Ablageart ----------

        void ShowModeHints()
        {
            lblMirrorWarn.Visible = rbMirror.Checked;
            lblMirrorTip.Visible = rbMirror.Checked && TargetSetup.IsCloud(kind);
            if (page == Page.Mode) ShowStep();   // verschlüsselt hat mehr Schritte
        }

        // ---------- Verbindungstest ----------

        BackupTarget Current()
        {
            return new BackupTarget
            {
                Kind = kind,
                Path = place,
                Remote = TargetSetup.IsCloud(kind) && account != null ? account.Remote : "",
                Mode = mode,
            };
        }

        string Key()
        {
            var t = Current();
            // mit Ablageart: ob der Ordner passt, hängt auch von ihr ab (TargetSetup.ModeBlocker)
            return t.Kind + "|" + t.Remote + "|" + t.Path + "|" + t.Mode;
        }

        string Where()
        {
            return TargetSetup.Where(Current(), account?.Name);
        }

        void EnterTest()
        {
            lblHead.Text = L.T("Verbindungstest");
            lblTestTarget.Text = L.F("Ziel: {0}", Where());
            lblSummary.Text = L.F("Ablageart: {0}", BackupStatus.ModeText(mode)) + "\r\n" +
                L.F("Name im Auftrag: {0} (später änderbar mit „Umbenennen …“)", NewName());
            lblReadable.Visible = TargetSetup.IsCloud(kind) && mode != StoreMode.Encrypted;
            lblSaveError.Text = "";
            if (testedKey == Key()) return;   // für diesen Ort schon bestanden
            RunTest();
        }

        // Name des neuen Ziels: Kontoname (Cloud) bzw. letzter Ordnername, eindeutig im Auftrag (z. B. „Dropbox 2“)
        string NewName()
        {
            var taken = new List<string>();
            foreach (var x in job.Targets) taken.Add(x.Name);
            return TargetSetup.SuggestName(Current(), account?.Name, taken);
        }

        void RunTest()
        {
            if (pending > 0) return;
            testedKey = null;
            ResetSecret();
            lblTestState.Text = L.T("Verbindung wird getestet …");
            lblTestState.ForeColor = SystemColors.ControlText;
            lblTestDetail.Text = "";
            testBar.Visible = true;
            btnRetest.Visible = false;
            lblSaveError.Text = "";
            var t = Current();
            string key = Key();
            var p = work;
            var j = job;
            // auch während einer Sicherung: mit einem Konto auf einer Kopie der Konfiguration (TargetSetup); danach nachsehen,
            // was im Ordner liegt (passt er zur Ablageart, folgt ein Kennwortschritt?)
            Background(() => PlaceCheck.Run(j, t, p), (r, ex) =>
            {
                if (ex == null && r.Test.Ok && r.Blocker == null) { secretStep = r.Step; jobHasPassword = r.JobHasPassword; repoPlace = r.Place; }
                string msg = ex != null ? Message(ex) : !r.Test.Ok ? r.Test.Message : r.Blocker;
                ShowTestResult(ex == null && r.Test.Ok && r.Blocker == null, msg, key);
                ShowStep();
                UpdateNext();
                // bestanden: Enter speichert (während des Tests war „Speichern“ gesperrt, der Fokus lag woanders)
                if (page == Page.Test && btnNext.Enabled) btnNext.Focus();
            });
        }

        void ShowTestResult(bool ok, string message, string key)
        {
            testBar.Visible = false;
            btnRetest.Visible = true;
            if (ok)
            {
                testedKey = key;
                lblTestState.Text = "✔ " + L.T("Verbindung in Ordnung.");
                lblTestState.ForeColor = Color.FromArgb(0, 120, 60);
                lblTestDetail.Text = L.T("Zielordner vorhanden, Testdatei geschrieben, gelesen und wieder gelöscht.")
                    + (mode == StoreMode.Encrypted ? "\r\n" + PlaceNote() : "");
            }
            else
            {
                lblTestState.Text = "✖ " + L.T("Der Verbindungstest ist fehlgeschlagen.");
                lblTestState.ForeColor = Color.Firebrick;
                lblTestDetail.Text = message;
            }
        }

        // ---------- Speichern ----------

        void Save()
        {
            if (testedKey != Key()) return;   // nur nach bestandenem Test
            string name = NewName();
            string err = TargetSetup.TargetNameError(name, job);
            if (err != null) { (page == Page.Sheet ? lblSheetError : lblSaveError).Text = err; return; }
            var t = Current();
            t.Name = name;
            if (mode == StoreMode.Encrypted) TakeEncrypted(t);
            Result = t;
            DialogResult = DialogResult.OK;
        }

        // ---------- Hintergrund und Schließen ----------

        static string Message(Exception ex)
        {
            if (ex is OperationCanceledException) return L.T("Abgebrochen.");
            return ex.Message;
        }

        // work im Hintergrund (rclone), done danach im Oberflächen-Thread; solange ist „Weiter“/„Zurück“ gesperrt
        void Background<T>(Func<T> work, Action<T, Exception> done)
        {
            pending++;
            UpdateNext();
            System.Threading.Tasks.Task.Run(() =>
            {
                T r = default(T);
                Exception err = null;
                try { r = work(); }
                catch (Exception ex) { err = ex; }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        pending--;
                        if (closeWhenIdle) { if (pending == 0) { closeWhenIdle = false; Close(); } return; }
                        done(r, err);
                        UpdateNext();
                    });
                }
                catch (InvalidOperationException) { }   // Fenster schon zerstört
            });
        }

        // Schließen während rclone läuft: abbrechen (Verbindungstest räumt seine Testdatei selbst auf), dann schließen
        void OnClosing(object sender, FormClosingEventArgs e)
        {
            ClearSecrets();   // nach „Fertig“ hat der Auftrag das neue Kennwort schon (TakeEncrypted)
            if (pending == 0 || DialogResult == DialogResult.OK && Result != null) return;
            e.Cancel = true;
            closeWhenIdle = true;
            work.Cancel = true;
            work = new Progress();
            btnCancel.Enabled = btnNext.Enabled = btnBack.Enabled = false;
            lblStep.Text = L.T("Wird abgebrochen …");
        }

        static void OpenUrl(string url)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception) { }
        }

        // ---------- Bildschirmfotos ----------

        /// <summary>Nur für Bildschirmfotos (--shot … ziel[:seite] data=&lt;Testordner&gt;): der Assistent auf einer Seite, ohne
        /// rclone-Aufruf. Seiten: art (Vorgabe), ort (Netz), konto (Google mit Anleitung), ordner (Baum ohne Abruf),
        /// ablage (Spiegel bei Cloud), test (bestanden), name (Verbindungstest mit Spiegel, wie früher der Schritt „Name“);
        /// verschluesselt, kennwort, verbinden, blatt (Ablageart „verschlüsselt“ und ihre Seiten, ohne restic-Aufruf);
        /// login/frage: Anmeldefenster.</summary>
        internal static Form ForShot(string mode)
        {
            string sub = mode.Contains(":") ? mode.Substring(mode.IndexOf(':') + 1) : @"art";
            if (sub == @"login") return LoginForm.ForShot(TargetKind.Dropbox, null);
            if (sub == @"frage") return LoginForm.ForShot(TargetKind.GoogleDrive, SharedClientIdQuestion());
            BackupJob job = null;
            try { var jobs = JobStore.Load(); if (jobs.Count > 0) job = jobs[0]; } catch (Exception) { }
            var w = new TargetWizard(job);
            if (sub == @"art") return w;
            if (sub == @"dropbox")
            {
                // Konto-Schritt bei Dropbox: mit dem Hinweis, warum der Anbieter nach „rclone“ fragt
                w.kind = TargetKind.Dropbox;
                w.rbKind[TargetKind.Dropbox].Checked = true;
                w.GoTo(Page.Account);
                return w;
            }
            if (sub == @"ort")
            {
                w.kind = TargetKind.Network;
                w.rbKind[TargetKind.Network].Checked = true;
                w.txtPath.Text = @"\\nas\sicherung\Archiv";
                w.GoTo(Page.Place);
                return w;
            }
            w.kind = TargetKind.GoogleDrive;
            w.rbKind[TargetKind.GoogleDrive].Checked = true;
            Account acc = null;
            try { acc = AccountStore.Load().Find(a => a.Kind == TargetKind.GoogleDrive); } catch (Exception) { }
            w.account = acc ?? new Account { Remote = @"drive-shot", Name = "Google Drive", Kind = TargetKind.GoogleDrive };
            w.place = @"Sicherung/Archiv";
            if (sub == @"konto") { w.GoTo(Page.Account); return w; }
            if (sub == @"ordner")
            {
                // Baum wie nach dem Laden, ohne rclone
                w.treeFor = w.account.Remote;
                var root = new TreeNode("/  (" + w.account.Name + ")") { Tag = "" };
                foreach (string n in new[] { @"Archiv", @"Fotos", @"Sicherung" })
                {
                    var c = new TreeNode(n) { Tag = n };
                    c.Nodes.Add(Loading());
                    root.Nodes.Add(c);
                }
                var s = root.Nodes[2];
                s.Nodes.Clear();
                var a = new TreeNode(@"Archiv") { Tag = @"Sicherung/Archiv" };
                s.Nodes.Add(a);
                w.tree.Nodes.Add(root);
                root.Expand(); s.Expand();
                w.tree.SelectedNode = a;
                w.GoTo(Page.Folder);
                return w;
            }
            if (sub == @"ablage") { w.rbMirror.Checked = true; w.GoTo(Page.Mode); return w; }
            if (sub == @"test")
            {
                w.GoTo(Page.Mode);
                w.testedKey = w.Key();
                w.GoTo(Page.Test);
                w.ShowTestResult(true, "", w.testedKey);
                w.UpdateNext();
                return w;
            }
            if (sub == @"name")
            {
                // früher eigener Schritt „Name“; heute der Verbindungstest mit Spiegel und Namen in der Zusammenfassung
                w.mode = StoreMode.Mirror;
                w.rbMirror.Checked = true;
                w.GoTo(Page.Mode);
                w.testedKey = w.Key();
                w.GoTo(Page.Test);
                w.ShowTestResult(true, "", w.testedKey);
                w.UpdateNext();
                return w;
            }
            // verschlüsselt: Ablageart, Kennwort, Verbinden (mit Auswahl der Marke), Notfallblatt
            if (sub == @"verschluesselt" || sub == @"kennwort" || sub == @"verbinden" || sub == @"blatt") w.ShotEncrypted(sub);
            return w;
        }

        // rclones Frage nach der gemeinsamen Client-ID (Text wie von rclone 1.76.0, siehe tests/…/drive-client_id_warning.json)
        static ConfigStep SharedClientIdQuestion()
        {
            var s = new ConfigStep
            {
                State = @"client_id_warning",
                Name = @"config_shared_client_id",
                Help = @"rclone's shared Google Drive client_id is being retired and will stop working during 2026.
Create your own to avoid interruption: https://rclone.org/drive/#making-your-own-client-id

Continue using the shared client_id anyway?",
                Default = @"false",
                Exclusive = true,
            };
            s.Examples.Add(new KeyValuePair<string, string>(@"true", @"Yes"));
            s.Examples.Add(new KeyValuePair<string, string>(@"false", @"No"));
            return s;
        }
    }
}
