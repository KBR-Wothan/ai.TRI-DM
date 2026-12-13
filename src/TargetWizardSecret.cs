using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>
    /// Seiten des Zielassistenten für die Ablageart „verschlüsselt“: Kennwort festlegen bzw. vorhandene Sicherung verbinden,
    /// dann das Notfallblatt. Die Entscheidungen trifft TargetSetup (ModeBlocker, SecretNeeded, ConnectCheck, ConnectTag,
    /// SheetJob); hier wird nur dargestellt und weitergeleitet. Der Assistent schreibt nichts in den Datenordner und nichts ans
    /// Ziel: Das neue Kennwort steht nach „Fertig“ am Auftrag (PendingPassword), Repository-Kennung und Marke am neuen Ziel
    /// (PendingRepoId, PendingTag); abgelegt wird erst beim Speichern des Auftrags (JobSecret.ApplyPending).
    /// </summary>
    public sealed partial class TargetWizard
    {
        // Zustand (gilt für den zuletzt bestandenen Verbindungstest)
        SecretStep secretStep = SecretStep.Create;
        bool jobHasPassword;
        RepoPlace repoPlace = RepoPlace.Empty;
        string newPassword;              // neues bzw. beim Verbinden eingegebenes Kennwort; bei „Fertig“ an den Auftrag
        string connectedRepoId, connectedTag;
        string sheetPath;                // zuletzt gespeichertes Notfallblatt
        bool clearingBoxes;

        // Kennwort / Verbinden
        readonly TableLayoutPanel pnlCreate = Table(), pnlConnect = Table();
        readonly RadioButton rbGenerate = new RadioButton(), rbOwn = new RadioButton();
        readonly TextBox txtGenerated = new TextBox(), txtPw1 = new TextBox(), txtPw2 = new TextBox(), txtConnectPw = new TextBox();
        readonly CheckBox cbShowPw = new CheckBox();
        readonly FlowLayoutPanel rowConnectPw = new FlowLayoutPanel();
        readonly Label lblConnectOwn = new Label(), lblConnectState = new Label(), lblTagHead = new Label(), lblTagInfo = new Label(), lblSecretError = new Label();
        readonly ComboBox cmbTag = new ComboBox();
        readonly ProgressBar secretBar = new ProgressBar();
        // Notfallblatt
        readonly Label lblSheetInfo = new Label(), lblSheetSaved = new Label(), lblSheetWarn = new Label(), lblSheetError = new Label();
        readonly CheckBox cbSheetConfirmed = new CheckBox();
        Button btnSheetSave, btnSheetOpen;

        static TableLayoutPanel Table()
        {
            var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Dock = DockStyle.Top, Margin = Padding.Empty };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return t;
        }

        static Label Indent(Label l)
        {
            l.Margin = new Padding(18, l.Margin.Top, 0, l.Margin.Bottom);
            l.MaximumSize = new Size(TextWidth - 18, 0);
            return l;
        }

        static Label FieldLabel(string text)
        {
            var l = UiUtil.Lbl(text);
            l.Margin = new Padding(0, 7, 6, 3);
            return l;
        }

        static TextBox PwBox(TextBox b)
        {
            b.Width = 300; b.Margin = new Padding(0, 4, 0, 3); b.UseSystemPasswordChar = true;
            return b;
        }

        // ---------- Seiten aufbauen ----------

        void BuildSecret()
        {
            NewPage(Page.Secret, out var t);

            // neues Kennwort
            pnlCreate.Controls.Add(Txt(new Label(), L.T("Die Sicherung wird mit einem Kennwort verschlüsselt. Es gilt für alle verschlüsselten Ziele dieses Auftrags und steht im nächsten Schritt auf dem Notfallblatt."), false, 0, 8));
            rbGenerate.AutoSize = true; rbGenerate.Text = L.T("Kennwort erzeugen (empfohlen)"); rbGenerate.Font = new Font(Font, FontStyle.Bold); rbGenerate.Margin = new Padding(0, 2, 0, 0);
            rbGenerate.Checked = true;
            rbGenerate.CheckedChanged += delegate { ShowOwnFields(); };
            pnlCreate.Controls.Add(rbGenerate);
            pnlCreate.Controls.Add(Indent(Txt(new Label(), L.T("30 zufällige Zeichen in Gruppen – sicher und gut abzuschreiben."), true, 0, 2)));
            PwBox(txtGenerated); txtGenerated.ReadOnly = true; txtGenerated.Font = new Font(@"Consolas", 10f); txtGenerated.Margin = new Padding(18, 2, 0, 6);
            pnlCreate.Controls.Add(txtGenerated);
            rbOwn.AutoSize = true; rbOwn.Text = L.T("Eigenes Kennwort eingeben"); rbOwn.Font = new Font(Font, FontStyle.Bold); rbOwn.Margin = new Padding(0, 8, 0, 0);
            pnlCreate.Controls.Add(rbOwn);
            var grid = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Margin = new Padding(18, 2, 0, 0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.Controls.Add(FieldLabel("Kennwort:"), 0, 0); grid.Controls.Add(PwBox(txtPw1), 1, 0);
            grid.Controls.Add(FieldLabel("Wiederholen:"), 0, 1); grid.Controls.Add(PwBox(txtPw2), 1, 1);
            pnlCreate.Controls.Add(grid);
            pnlCreate.Controls.Add(Indent(Txt(new Label(), L.T("Mindestens 12 Zeichen; nur Buchstaben ohne Umlaute, Ziffern und gängige Satzzeichen."), true, 0, 4)));
            t.Controls.Add(pnlCreate);

            // vorhandene Sicherung verbinden
            pnlConnect.Controls.Add(Txt(new Label(), L.T("Im Zielordner liegt schon eine verschlüsselte Sicherung. Mit ihrem Kennwort lässt sie sich in diesem Auftrag fortsetzen."), false, 0, 6));
            var note = Txt(new Label(), "⚠ " + L.T("Verbinden ist für den Wechsel auf einen neuen Rechner gedacht. Zwei Rechner dürfen nicht nebeneinander in dieselbe Sicherung schreiben."), false, 0, 8);
            note.ForeColor = Color.FromArgb(160, 80, 0);
            pnlConnect.Controls.Add(note);
            rowConnectPw.AutoSize = true; rowConnectPw.WrapContents = false; rowConnectPw.Margin = new Padding(0);
            rowConnectPw.Controls.Add(FieldLabel("Kennwort der Sicherung:")); rowConnectPw.Controls.Add(PwBox(txtConnectPw));
            txtConnectPw.TextChanged += delegate { if (!clearingBoxes) ResetConnect(); };
            pnlConnect.Controls.Add(rowConnectPw);
            pnlConnect.Controls.Add(Txt(lblConnectOwn, L.T("Der Auftrag hat schon ein Kennwort; die Sicherung wird damit geöffnet."), true, 0, 6));
            pnlConnect.Controls.Add(Txt(lblConnectState, "", false, 4, 4));
            lblTagHead.Font = new Font(Font, FontStyle.Bold);
            pnlConnect.Controls.Add(Txt(lblTagHead, L.T("Welche Sicherung fortsetzen?"), false, 6, 2));
            pnlConnect.Controls.Add(Txt(lblTagInfo, L.T("In diesem Ordner liegen Stände mehrerer Aufträge. Dieser Auftrag sichert unter der gewählten Kennung weiter."), true, 0, 2));
            cmbTag.DropDownStyle = ComboBoxStyle.DropDownList; cmbTag.Width = 300; cmbTag.Margin = new Padding(0, 2, 0, 4);
            pnlConnect.Controls.Add(cmbTag);
            secretBar.Style = ProgressBarStyle.Marquee; secretBar.Width = 300; secretBar.Height = 16; secretBar.Margin = new Padding(0, 4, 0, 8);
            pnlConnect.Controls.Add(secretBar);
            t.Controls.Add(pnlConnect);

            cbShowPw.AutoSize = true; cbShowPw.Text = L.T("Kennwort anzeigen"); cbShowPw.Margin = new Padding(0, 8, 0, 0);
            cbShowPw.CheckedChanged += delegate { ShowPasswords(); };
            t.Controls.Add(cbShowPw);
            t.Controls.Add(Error(lblSecretError));
        }

        void BuildSheet()
        {
            NewPage(Page.Sheet, out var t);
            t.Controls.Add(Txt(lblSheetInfo, "", false, 0, 10));
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 2) };
            btnSheetSave = UiUtil.Btn("Notfallblatt speichern …", delegate { SaveSheet(); });
            btnSheetSave.Margin = new Padding(0, 3, 6, 3);
            btnSheetOpen = UiUtil.Btn("Öffnen", delegate { if (sheetPath != null) OpenUrl(sheetPath); });
            row.Controls.Add(btnSheetSave); row.Controls.Add(btnSheetOpen);
            t.Controls.Add(row);
            t.Controls.Add(Txt(lblSheetSaved, "", true, 0, 10));
            cbSheetConfirmed.AutoSize = true; cbSheetConfirmed.Margin = new Padding(0, 6, 0, 2);
            cbSheetConfirmed.CheckedChanged += delegate { ShowSheetState(); };
            t.Controls.Add(cbSheetConfirmed);
            Txt(lblSheetWarn, "⚠ " + L.T("Ohne Bestätigung wird dieses Ziel nicht gesichert."), false, 4, 6);
            lblSheetWarn.ForeColor = Color.FromArgb(160, 80, 0);
            t.Controls.Add(lblSheetWarn);
            t.Controls.Add(Error(lblSheetError));
        }

        // ---------- Verbindungstest: was liegt im Ordner? ----------

        /// <summary>Ergebnis des Verbindungstests samt der Prüfung, was im Zielordner liegt (im Hintergrund).</summary>
        sealed class PlaceCheck
        {
            public TargetCheck Test;
            public RepoPlace Place;
            public string Blocker;
            public SecretStep Step;
            public bool JobHasPassword;

            public static PlaceCheck Run(BackupJob job, BackupTarget t, Progress p)
            {
                var r = new PlaceCheck { Test = TargetSetup.Test(t, p) };
                if (!r.Test.Ok) return r;
                r.Place = TargetSetup.Probe(t, p, out string msg);
                r.Blocker = TargetSetup.ModeBlocker(r.Place, t.Mode, msg);
                if (r.Blocker == null && t.Mode == StoreMode.Encrypted)
                {
                    r.Step = TargetSetup.SecretNeeded(job, r.Place);
                    r.JobHasPassword = TargetSetup.JobPassword(job) != null;
                }
                return r;
            }
        }

        // Satz zum Ordner nach bestandenem Test (verschlüsselt)
        string PlaceNote()
        {
            switch (repoPlace)
            {
                case RepoPlace.Repository: return L.T("Im Zielordner liegt schon eine verschlüsselte Sicherung. Im nächsten Schritt lässt sie sich verbinden.");
                case RepoPlace.Empty: return L.T("Der Zielordner ist leer: Die verschlüsselte Sicherung wird dort beim ersten Lauf angelegt.");
                case RepoPlace.Foreign:
                case RepoPlace.Unreachable: return "";
                default: throw new NotSupportedException(@"RepoPlace " + repoPlace);
            }
        }

        /// <summary>Ein neuer Test (anderer Ort oder andere Ablageart): Kennwort, Verbindung und Blatt gelten nicht mehr.</summary>
        void ResetSecret()
        {
            secretStep = SecretStep.Create;
            jobHasPassword = false;
            newPassword = null;
            ResetConnect();
            ResetSheet();
        }

        // ---------- Kennwort / Verbinden ----------

        void EnterSecret()
        {
            newPassword = null;
            ResetConnect();
            ResetSheet();
            lblSecretError.Text = "";
            cbShowPw.Checked = false;
            ShowPasswords();
            if (secretStep == SecretStep.Blocked)
            {
                // das Kennwort des Auftrags ist nicht lesbar: weder ein neues noch ein anderes – erst „Kennwort eingeben …“
                lblHead.Text = L.T("Kennwort der verschlüsselten Sicherung");
                pnlCreate.Visible = pnlConnect.Visible = cbShowPw.Visible = false;
                lblSecretError.Text = TargetSetup.BlockedText;
                return;
            }
            bool create = secretStep == SecretStep.Create;
            pnlCreate.Visible = create;
            pnlConnect.Visible = !create;
            if (create)
            {
                lblHead.Text = L.T("Kennwort der verschlüsselten Sicherung");
                txtGenerated.Text = JobSecret.Generate();
                ShowOwnFields();
                cbShowPw.Visible = true;
            }
            else
            {
                lblHead.Text = L.T("Vorhandene Sicherung verbinden");
                rowConnectPw.Visible = !jobHasPassword;
                lblConnectOwn.Visible = jobHasPassword;
                cbShowPw.Visible = !jobHasPassword;
                if (!jobHasPassword) txtConnectPw.Focus();
            }
        }

        void ShowOwnFields()
        {
            txtGenerated.Enabled = rbGenerate.Checked;
            txtPw1.Enabled = txtPw2.Enabled = rbOwn.Checked;
            if (rbOwn.Checked && page == Page.Secret) txtPw1.Focus();
        }

        void ShowPasswords()
        {
            bool show = cbShowPw.Checked;
            foreach (var b in new[] { txtGenerated, txtPw1, txtPw2, txtConnectPw }) b.UseSystemPasswordChar = !show;
        }

        // Verbindung verworfen (anderes Kennwort getippt, neuer Test): Auswahl der Marke wieder ausblenden
        void ResetConnect()
        {
            connectedRepoId = null;
            connectedTag = null;
            if (secretStep == SecretStep.Connect) newPassword = null;
            lblConnectState.Text = "";
            lblTagHead.Visible = lblTagInfo.Visible = cmbTag.Visible = false;
            cmbTag.Items.Clear();
            secretBar.Visible = false;
        }

        /// <summary>„Weiter“ auf der Kennwortseite: true, wenn es zum Notfallblatt weitergeht. Verbinden öffnet die Sicherung im
        /// Hintergrund und geht danach selbst weiter (oder fragt nach der Marke).</summary>
        bool TakeSecret()
        {
            if (secretStep == SecretStep.Blocked) return false;
            lblSecretError.Text = "";
            if (secretStep == SecretStep.Create)
            {
                if (rbGenerate.Checked) { newPassword = txtGenerated.Text; return true; }
                string err = JobSecret.EntryError(txtPw1.Text);
                if (err == null && txtPw1.Text != txtPw2.Text) err = L.T("Die beiden Eingaben stimmen nicht überein.");
                if (err != null) { lblSecretError.Text = err; return false; }
                newPassword = txtPw1.Text;
                return true;
            }
            if (connectedRepoId != null)
            {
                // geöffnet, mehrere Marken: die gewählte übernehmen
                if (!(cmbTag.SelectedItem is string tag)) { lblSecretError.Text = L.T("Bitte wählen, welche Sicherung dieser Auftrag fortsetzt."); return false; }
                connectedTag = tag;
                return true;
            }
            Connect();
            return false;
        }

        void Connect()
        {
            var t = Current();
            var scratch = job.Clone();   // ConnectCheck merkt ein Kennwort am Auftrag vor – am echten erst bei „Fertig“
            string typed = jobHasPassword ? "" : txtConnectPw.Text;
            var p = work;
            lblConnectState.Text = L.T("Die Sicherung wird geöffnet …");
            lblConnectState.ForeColor = SystemColors.ControlText;
            secretBar.Visible = true;
            Background(() =>
            {
                string err = TargetSetup.ConnectCheck(scratch, t, typed, p, out var tags);
                return Tuple.Create(err, tags);
            }, (r, ex) =>
            {
                secretBar.Visible = false;
                lblConnectState.Text = "";
                if (page != Page.Secret) return;
                string err = ex != null ? Message(ex) : r.Item1;
                if (err != null) { lblSecretError.Text = err; return; }
                connectedRepoId = t.PendingRepoId;
                newPassword = jobHasPassword ? null : typed;
                string tag = TargetSetup.ConnectTag(job, r.Item2);
                if (tag != null) { connectedTag = tag; GoTo(Page.Sheet); return; }
                ShowTagChoice(r.Item2);
            });
        }

        // Im Repository liegen Stände mehrerer Marken: fragen, welche dieser Auftrag fortsetzt (die eigene ist vorgewählt)
        void ShowTagChoice(List<string> tags)
        {
            cmbTag.Items.Clear();
            foreach (string s in tags) cmbTag.Items.Add(s);
            cmbTag.SelectedItem = tags.Contains(ResticRepo.DefaultTag(job)) ? ResticRepo.DefaultTag(job) : null;
            lblConnectState.Text = "✔ " + L.T("Sicherung geöffnet.");
            lblConnectState.ForeColor = Color.FromArgb(0, 120, 60);
            lblTagHead.Visible = lblTagInfo.Visible = cmbTag.Visible = true;
            cmbTag.Focus();
        }

        void ClearSecretBoxes()
        {
            clearingBoxes = true;
            try { txtGenerated.Text = txtPw1.Text = txtPw2.Text = txtConnectPw.Text = ""; }
            finally { clearingBoxes = false; }
            cbShowPw.Checked = false;
        }

        // Beim Schließen: alle Kennwortfelder und das Client-Geheimnis leeren, das vorgemerkte Kennwort vergessen
        void ClearSecrets()
        {
            ClearSecretBoxes();
            txtClientSecret.Text = "";
            newPassword = null;
        }

        // ---------- Notfallblatt ----------

        void EnterSheet()
        {
            lblHead.Text = L.T("Notfallblatt");
            bool connect = secretStep == SecretStep.Connect;
            lblSheetInfo.Text = connect
                ? L.T("Für diese Sicherung gibt es schon ein Notfallblatt mit ihrem Kennwort. Haben Sie es noch, genügt die Bestätigung. Ein neues Blatt mit den Befehlen für dieses Ziel lässt sich hier trotzdem speichern.")
                : L.T("Das Notfallblatt enthält das Kennwort und die Befehle, mit denen sich die Daten auch ohne dieses Programm zurückholen lassen. Ohne Kennwort sind die gesicherten Daten unwiederbringlich verloren.") + "\r\n\r\n" +
                  L.T("Speichern Sie das Blatt, drucken Sie es aus und bewahren Sie es sicher auf – nicht nur in einem Ordner, der in diese verschlüsselte Sicherung geht.");
            cbSheetConfirmed.Text = connect ? L.T("Ich habe das Notfallblatt noch") : L.T("Ich habe das Notfallblatt gedruckt oder sicher abgelegt");
            lblSheetError.Text = "";
            ShowSheetState();
        }

        void ShowSheetState()
        {
            bool saved = sheetPath != null;
            btnSheetOpen.Enabled = saved;
            lblSheetSaved.Text = saved ? L.F("Gespeichert: {0}", sheetPath) : "";
            // Bestätigen erst nach dem Speichern – außer beim Verbinden: dann gibt es das Blatt schon
            cbSheetConfirmed.Enabled = saved || secretStep == SecretStep.Connect;
            if (!cbSheetConfirmed.Enabled) cbSheetConfirmed.Checked = false;
            lblSheetWarn.Visible = !cbSheetConfirmed.Checked;
        }

        void ResetSheet()
        {
            sheetPath = null;
            cbSheetConfirmed.Checked = false;
            lblSheetSaved.Text = "";
            lblSheetError.Text = "";
        }

        void SaveSheet()
        {
            lblSheetError.Text = "";
            string pw;
            try { pw = newPassword ?? TargetSetup.JobPassword(job); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { lblSheetError.Text = L.T("Das Kennwort des Auftrags ist nicht lesbar.") + " " + ex.Message; return; }
            if (pw == null) { lblSheetError.Text = L.T("Das Kennwort des Auftrags ist nicht lesbar."); return; }
            using (var d = new SaveFileDialog())
            {
                d.Title = L.T("Notfallblatt speichern");
                d.Filter = L.T("HTML-Seite") + @" (*.html)|*.html";
                d.DefaultExt = @"html";
                d.AddExtension = true;
                d.OverwritePrompt = true;
                d.FileName = TargetSetup.SheetFileName(job.Name);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var added = Current();
                    added.Name = NewName();
                    added.PendingRepoId = connectedRepoId;
                    added.PendingTag = connectedTag;
                    List<Account> accs;
                    try { accs = AccountStore.Load(); } catch (Exception) { accs = new List<Account>(); }
                    // „Notfallblatt …“ im Auftragsfenster: der Auftrag ohne neues Ziel
                    var sheetJob = purpose == Purpose.Sheet ? TargetSetup.SheetJob(job) : TargetSetup.SheetJob(job, added);
                    EmergencySheet.Save(d.FileName, EmergencySheet.Html(sheetJob, pw, accs, DateTime.Now));
                    sheetPath = d.FileName;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    lblSheetError.Text = L.T("Das Notfallblatt ließ sich nicht speichern:") + " " + ex.Message;
                }
            }
            ShowSheetState();
        }

        // ---------- Speichern ----------

        // „Fertig“: Bestätigung, Verbindung und Kennwort vormerken – abgelegt wird erst mit dem Auftrag (JobSecret.ApplyPending)
        void TakeEncrypted(BackupTarget t)
        {
            t.SheetConfirmed = cbSheetConfirmed.Checked;
            if (connectedRepoId != null)
            {
                t.PendingRepoId = connectedRepoId;
                t.PendingTag = connectedTag;
            }
            if (newPassword != null) job.PendingPassword = newPassword;
        }

        // ---------- Bildschirmfotos ----------

        void ShotEncrypted(string sub)
        {
            rbEncrypted.Checked = true;
            GoTo(Page.Mode);
            if (sub == @"verschluesselt") return;
            mode = StoreMode.Encrypted;
            testedKey = Key();
            bool connect = sub == @"verbinden";
            repoPlace = connect ? RepoPlace.Repository : RepoPlace.Empty;
            secretStep = connect ? SecretStep.Connect : SecretStep.Create;
            if (sub == @"kennwort") { GoTo(Page.Secret); return; }
            if (connect)
            {
                // nach dem Öffnen: Stände zweier Aufträge, Auswahl der Marke (ohne restic)
                GoTo(Page.Secret);
                txtConnectPw.Text = @"ABCDE-FGHJK-LMNPQ-RSTUV";
                connectedRepoId = new string('0', 64);
                ShowTagChoice(new List<string> { @"csam-1a2b3c4d", ResticRepo.DefaultTag(job) });
                return;
            }
            // Notfallblatt gespeichert, noch nicht bestätigt
            newPassword = JobSecret.Generate();
            GoTo(Page.Sheet);
            sheetPath = @"D:\Notfall\" + TargetSetup.SheetFileName(job.Name);
            ShowSheetState();
        }
    }
}
