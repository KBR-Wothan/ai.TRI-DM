using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>Grundlegende Einstellungen: Sprache, Quarantäne-Ordner und sein Verhalten, Ordner für Ergebnisdateien.</summary>
    public class SettingsForm : Form
    {
        readonly ComboBox cbLang = new ComboBox();
        /// <summary>Quarantäne-Ordner: frei eintippbar, die Liste bietet die zuletzt verwendeten Pfade an.</summary>
        readonly ComboBox txtQuar = new ComboBox();
        readonly TextBox txtCsv = new TextBox();
        readonly CheckBox cbPerRun = new CheckBox(), cbWarn = new CheckBox(), cbClean = new CheckBox(), cbAllFn = new CheckBox(), cbDeep = new CheckBox(), cbAskAi = new CheckBox();
        readonly NumericUpDown numName = new NumericUpDown();
        readonly TextBox txtKey = new TextBox();
        readonly Label lblKeyState = new Label(), lblAbbrCount = UiUtil.Lbl("");
        readonly ComboBox cbModel = new ComboBox();
        bool removeKey;
        Button btnOk, btnCheckKey;
        /// <summary>Prüfung des API-Schlüssels: nach dem Eintippen (kurz verzögert), über „Prüfen“ und beim Speichern.</summary>
        readonly System.Windows.Forms.Timer keyTimer = new System.Windows.Forms.Timer { Interval = 900 };
        int keySeq;
        bool keyChecking;
        string checkedKey, checkedModel;
        Claude.KeyCheck checkedResult;
        readonly string exeDir;
        readonly ToolTip tip = UiUtil.Tip();
        /// <summary>true, wenn eine andere Sprache gewählt wurde – das Hauptfenster wird dann neu aufgebaut.</summary>
        public bool LanguageChanged;
        /// <summary>true, wenn die Vorgabe für „Max. Dateiname“ geändert wurde.</summary>
        public bool NameChanged;
        /// <summary>Beim Öffnen gleich ins Feld für den Quarantäne-Ordner springen (z. B. wenn er vor einer Aktion als ungültig erkannt wurde).</summary>
        public bool FocusQuar;

        public SettingsForm(string exeDir)
        {
            this.exeDir = exeDir;
            Text = L.T("Einstellungen");
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var root = new TableLayoutPanel();
            root.ColumnCount = 1; root.AutoSize = true; root.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            root.Padding = new Padding(10); root.MinimumSize = new Size(760, 0);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            // --- Sprache ---
            var gLang = Group("Sprache");
            var tLang = Table(gLang, 2);
            cbLang.DropDownStyle = ComboBoxStyle.DropDownList; cbLang.Width = 220; cbLang.Margin = new Padding(6, 4, 3, 3);
            foreach (string n in L.Names) cbLang.Items.Add(n);
            cbLang.SelectedIndex = Math.Max(0, Array.IndexOf(L.Codes, L.Current));
            var lLang = UiUtil.Lbl("Sprache der Oberfläche:");
            string langHint = "Sprache aller Beschriftungen, Erklärungen, Meldungen und Ergebnisdateien. Beim Wechsel wird das Fenster neu aufgebaut; eine angezeigte Befundliste wird dabei geleert.";
            UiUtil.Hint(tip, lLang, langHint); UiUtil.Hint(tip, cbLang, langHint);
            tLang.Controls.Add(lLang, 0, 0);
            tLang.Controls.Add(cbLang, 1, 0);
            root.Controls.Add(gLang);

            // --- Audit ---
            var gAudit = Group("Audit");
            var tAudit = Table(gAudit, 2);
            AddCheck(tAudit, 0, cbDeep, "Beim Audit auch Zugriff auf jede Datei prüfen (langsamer)", Settings.GetBool("Zugriffspruefung", false),
                "An: Jede Datei und jeder Ordner wird probeweise zum Lesen, Ändern und Löschen geöffnet. Gemeldet wird, was nicht mehr vorhanden, gerade in Benutzung (z. B. in Excel geöffnet), nicht lesbar, schreibgeschützt oder nicht änderbar ist. Empfehlenswert vor größeren Umbenennungen oder Löschungen – dann fallen solche Dateien vorher auf und nicht erst mitten im Lauf. Dauert deutlich länger, vor allem auf Netzlaufwerken.\n" +
                "Aus: Geprüft werden nur Namen, Größen, Pfade und Ordnerstruktur.");
            root.Controls.Add(gAudit);

            // --- Quarantäne ---
            var gQuar = Group("Quarantäne");
            var tQuar = Table(gQuar, 4);
            txtQuar.DropDownStyle = ComboBoxStyle.DropDown;
            txtQuar.MaxDropDownItems = MainForm.HistMax;
            txtQuar.Text = Settings.Get("Quarantaene", Path.Combine(exeDir, "Quarantäne"));
            MainForm.LoadHistory(txtQuar, MainForm.QuarHistKey, txtQuar.Text.Trim());
            string quarHint = "Zentraler Ordner für alles, was in Quarantäne verschoben wird – von „Entferne Datenmüll“, „Entferne leere Ordner“, „Finde inhaltlich gleiche Dateien“, „Bearbeite übergroße Dateien“ und der Befundliste sowie für die Sicherungen von Dokumenten, deren Verweise angepasst werden. " +
                "Der ursprüngliche Pfad wird darin nachgebildet, z. B. …\\Quarantäne\\V\\Ordner\\Datei. Relative Angaben gelten ab dem Programmordner. Über den Pfeil rechts im Feld lassen sich die zuletzt verwendeten zehn Ordner auswählen.";
            AddPathRow(tQuar, 0, "Ordner:", txtQuar, quarHint, "Quarantäne-Ordner wählen", true);
            var lQuarNote = UiUtil.Lbl("Entfernte Elemente lassen sich von hier mit „Rückgängig…“ zurückholen.");
            lQuarNote.ForeColor = SystemColors.GrayText; lQuarNote.Margin = new Padding(6, 0, 3, 3);
            tQuar.Controls.Add(lQuarNote, 1, 1); tQuar.SetColumnSpan(lQuarNote, 3);
            Shown += delegate { if (FocusQuar) { txtQuar.Focus(); txtQuar.SelectAll(); } };
            AddCheck(tQuar, 2, cbPerRun, "Je Lauf einen eigenen Unterordner mit Datum und Uhrzeit anlegen", Settings.GetBool("QuarantaeneJeLauf", false),
                "An: Jeder Lauf legt seine Dateien unter …\\Quarantäne\\2026-01-31_14-05-09\\… ab. So bleibt erkennbar, was wann verschoben wurde, und ein einzelner Lauf lässt sich leicht prüfen oder endgültig löschen.\nAus: Alle Läufe teilen sich eine Ordnerstruktur; bei gleichem Namen wird „(2)“, „(3)“ … angehängt.");
            AddCheck(tQuar, 3, cbWarn, "Hinweisen, wenn der Quarantäne-Ordner auf einem anderen Laufwerk liegt als die Daten", Settings.GetBool("QuarantaeneHinweis", true),
                "Auf demselben Laufwerk wird nur der Verzeichniseintrag umgehängt – das geht sofort und braucht keinen Platz. Auf einem anderen Laufwerk wird jede Datei kopiert, per SHA-256-Prüfsumme verglichen und erst dann am Ursprung gelöscht. Der Hinweis erscheint in der Sicherheitsabfrage vor dem Verschieben.");
            AddCheck(tQuar, 4, cbClean, "Leere Unterordner der Quarantäne nach „Rückgängig…“ entfernen", Settings.GetBool("QuarantaeneAufraeumen", true),
                "An: Nach dem Wiederherstellen werden leer gewordene Unterordner in der Quarantäne gelöscht. Der Quarantäne-Ordner selbst und alles außerhalb bleiben unberührt.");
            root.Controls.Add(gQuar);

            // --- Vorgaben ---
            var gDef = Group("Vorgaben");
            var tDef = Table(gDef, 2);
            int nd; if (!int.TryParse(Settings.Get("VorgabeDateiname", "50"), out nd) || nd < 8 || nd > 255) nd = 50;
            numName.Minimum = 8; numName.Maximum = 255; numName.Value = nd; numName.Width = 80; numName.Margin = new Padding(6, 4, 3, 3);
            var lName = UiUtil.Lbl("Max. Dateiname beim Programmstart:");
            string nameHint = "Mit diesem Wert startet das Feld „Max. Dateiname“ (Zeichen ohne Dateiendung). Ab Werk 50. Ein geladenes Profil hat Vorrang.";
            UiUtil.Hint(tip, lName, nameHint); UiUtil.Hint(tip, numName, nameHint);
            tDef.Controls.Add(lName, 0, 0);
            tDef.Controls.Add(numName, 1, 0);
            AddCheck(tDef, 1, cbAllFn, "Alle Funktionen immer anzeigen", Settings.GetBool("AlleFunktionen", false),
                "Aus: Die Funktionsauswahl zeigt nur die häufig gebrauchten Funktionen; die übrigen erscheinen über „Weitere Funktionen anzeigen…“.\nAn: Alle Funktionen stehen immer in der Auswahl, nach Aufgaben gruppiert.");
            root.Controls.Add(gDef);

            // --- Abkürzungen ---
            var gAbbr = Group("Abkürzungen");
            var tAbbr = Table(gAbbr, 2);
            ShowAbbrCount();
            var bAbbr = UiUtil.Btn("Bearbeiten…", delegate
            {
                using (var f = new AbbrForm((int)numName.Value)) { f.ShowDialog(this); if (f.Saved) ShowAbbrCount(); }
            });
            string abbrHint = "Abkürzungen und Wörter, die beim Kürzen zu langer Namen wegfallen dürfen. „Bearbeiten…“ öffnet die Liste; sie wird dort gespeichert und gilt für alle, die das Programm aus diesem Ordner starten.";
            UiUtil.Hint(tip, lblAbbrCount, abbrHint); UiUtil.Hint(tip, bAbbr, abbrHint);
            tAbbr.Controls.Add(lblAbbrCount, 0, 0); tAbbr.Controls.Add(bAbbr, 1, 0);
            root.Controls.Add(gAbbr);

            // --- KI ---
            var gAi = Group("KI-Kürzung (Claude)");
            var tAi = Table(gAi, 4);
            var lKey = UiUtil.Lbl("API-Schlüssel:");
            txtKey.UseSystemPasswordChar = true; txtKey.Dock = DockStyle.Fill; txtKey.Margin = new Padding(6, 4, 3, 3);
            string keyHint = "Schlüssel für die Claude-API von Anthropic (beginnt mit „sk-ant-“). Er wird nach dem Eingeben bei Anthropic geprüft, verschlüsselt gespeichert und lässt sich nur mit Ihrem Windows-Konto auf diesem Rechner wieder lesen. Leer lassen, um den bisherigen Schlüssel zu behalten.";
            UiUtil.Hint(tip, lKey, keyHint); UiUtil.Hint(tip, txtKey, keyHint);
            btnCheckKey = UiUtil.Btn("Prüfen", delegate { CheckKeyNow(); });
            UiUtil.Hint(tip, btnCheckKey, "Prüft bei Anthropic, ob der eingegebene – oder, bei leerem Feld, der gespeicherte – Schlüssel gültig ist und das gewählte Modell nutzen darf. Es wird kein Text gesendet, und es entstehen keine Kosten.");
            var btnDelKey = UiUtil.Btn("Schlüssel entfernen", delegate { removeKey = true; txtKey.Text = ""; ShowKeyState(); });
            UiUtil.Hint(tip, btnDelKey, "Entfernt den gespeicherten Schlüssel beim Speichern.");
            tAi.Controls.Add(lKey, 0, 0); tAi.Controls.Add(txtKey, 1, 0); tAi.Controls.Add(btnCheckKey, 2, 0); tAi.Controls.Add(btnDelKey, 3, 0);
            lblKeyState.AutoSize = true; lblKeyState.Margin = new Padding(6, 0, 3, 4); lblKeyState.ForeColor = SystemColors.GrayText;
            lblKeyState.MaximumSize = new Size(560, 0);
            tAi.Controls.Add(lblKeyState, 1, 1); tAi.SetColumnSpan(lblKeyState, 3);
            txtKey.TextChanged += delegate
            {
                if (txtKey.Text.Length > 0) removeKey = false;
                keySeq++; keyChecking = false;   // eine laufende Prüfung gilt dem alten Text
                if (btnOk != null) { btnOk.Enabled = true; UseWaitCursor = false; }   // auch ein wartendes Speichern entfällt
                ShowKeyState();
                keyTimer.Stop(); keyTimer.Start();
            };
            keyTimer.Tick += delegate { keyTimer.Stop(); CheckTypedKey(); };
            FormClosed += delegate { keyTimer.Stop(); keySeq++; };
            var lModel = UiUtil.Lbl("Modell:");
            cbModel.DropDownStyle = ComboBoxStyle.DropDownList; cbModel.Width = 220; cbModel.Margin = new Padding(6, 4, 3, 3);
            foreach (string m in Claude.Models) cbModel.Items.Add(m);
            cbModel.SelectedIndex = Math.Max(0, Array.IndexOf(Claude.Models, Claude.Model));
            cbModel.SelectedIndexChanged += delegate { ShowKeyState(); if (txtKey.Text.Trim().Length > 0) { keyTimer.Stop(); keyTimer.Start(); } };
            string modelHint = "claude-opus-5-5: beste Vorschläge (Vorgabe).\nclaude-sonnet-5-5: schneller und günstiger.\nclaude-haiku-5-5: am günstigsten, für sehr viele Namen.";
            UiUtil.Hint(tip, lModel, modelHint); UiUtil.Hint(tip, cbModel, modelHint);
            tAi.Controls.Add(lModel, 0, 2); tAi.Controls.Add(cbModel, 1, 2);
            AddCheck(tAi, 3, cbAskAi, "Vor dem Senden an Claude nachfragen", Claude.AskFirst,
                "An: Vor jeder Übertragung an Claude fragt das Programm nach.\nAus: Es sendet ohne Rückfrage und nennt in der Statuszeile, was gesendet wurde.\nGilt für alle, die das Programm aus diesem Ordner starten.");
            int row = 4;
            foreach (string info in new[] { "Den Schlüssel gibt es in der Claude Console (platform.claude.com) unter „API Keys“.", "Abgerechnet wird über Ihr Anthropic-Konto." })
            {
                var lAiInfo = UiUtil.Lbl(info);
                lAiInfo.ForeColor = SystemColors.GrayText; lAiInfo.Margin = new Padding(6, row == 4 ? 4 : 0, 3, 3);
                tAi.Controls.Add(lAiInfo, 1, row); tAi.SetColumnSpan(lAiInfo, 3);
                row++;
            }
            ShowKeyState();
            root.Controls.Add(gAi);

            // --- Ergebnisdateien ---
            var gCsv = Group("Ergebnisdateien (CSV)");
            var tCsv = Table(gCsv, 4);
            txtCsv.Text = Settings.Get("Ergebnisordner", "");
            AddPathRow(tCsv, 0, "Ordner:", txtCsv, "Ordner, in dem die Ergebnisdateien (ArchiveManager-Ergebnis-….csv) gespeichert werden. Leer = Programmordner. Ist der Ordner nicht beschreibbar, wird in „Dokumente“ gespeichert.",
                "Ordner für die Ergebnisdateien wählen", false);
            var lCsv = UiUtil.Lbl("Leer lassen, um die Ergebnisdateien im Programmordner zu speichern.");
            lCsv.ForeColor = SystemColors.GrayText;
            tCsv.Controls.Add(lCsv, 1, 1); tCsv.SetColumnSpan(lCsv, 3);
            root.Controls.Add(gCsv);

            // --- Schaltflächen ---
            var bottom = new FlowLayoutPanel();
            bottom.FlowDirection = FlowDirection.RightToLeft; bottom.AutoSize = true; bottom.Anchor = AnchorStyles.Right; bottom.Margin = new Padding(0, 8, 0, 0);
            var cancel = UiUtil.Btn("Abbrechen", null); cancel.DialogResult = DialogResult.Cancel;
            var ok = UiUtil.Btn("Speichern", delegate { Apply(); });
            ok.Font = new Font(Font, FontStyle.Bold);
            btnOk = ok;
            UiUtil.Hint(tip, ok, "Speichert die Einstellungen in der Datei „CSS ArchiveManager.ini“ neben dem Programm.");
            UiUtil.Hint(tip, cancel, "Schließt das Fenster, ohne etwas zu ändern.");
            bottom.Controls.Add(cancel); bottom.Controls.Add(ok);
            root.Controls.Add(bottom);

            Controls.Add(root);
            AcceptButton = ok; CancelButton = cancel;
        }

        string CurModel() { return Claude.Models[Math.Max(0, cbModel.SelectedIndex)]; }

        /// <summary>Schlüssel, der geprüft würde: der eingegebene, sonst der gespeicherte bzw. ANTHROPIC_API_KEY.</summary>
        string CandidateKey()
        {
            string k = txtKey.Text.Trim();
            if (k.Length > 0) return k;
            return removeKey ? null : Claude.Key();
        }

        /// <summary>Nach dem Eintippen oder Einfügen: vollständig aussehende Schlüssel gleich prüfen.</summary>
        void CheckTypedKey()
        {
            string k = txtKey.Text.Trim();
            if (k.Length < 40 || Claude.FormatProblem(k, true) != null) return;
            if (checkedResult != null && k == checkedKey && CurModel() == checkedModel) return;
            CheckKeyAsync(k, null);
        }

        void CheckKeyNow()
        {
            keyTimer.Stop();
            string k = CandidateKey();
            if (k == null) { ShowKeyState(); return; }
            CheckKeyAsync(k, null);
        }

        /// <summary>Prüft im Hintergrund; then läuft danach im Fenster-Thread, sofern inzwischen nichts anderes eingegeben wurde.</summary>
        void CheckKeyAsync(string key, Action then)
        {
            int seq = ++keySeq;
            string model = CurModel();
            keyChecking = true;
            btnCheckKey.Enabled = false;
            ShowKeyState();
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                Claude.KeyCheck r = Claude.CheckKey(key, model);
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (IsDisposed || seq != keySeq) return;
                        keyChecking = false;
                        btnCheckKey.Enabled = true;
                        checkedKey = key.Trim(); checkedModel = model; checkedResult = r;
                        ShowKeyState();
                        if (then != null) then();
                    });
                }
                catch (Exception) { }
            });
        }

        void ShowKeyState()
        {
            if (btnCheckKey != null && !keyChecking) btnCheckKey.Enabled = true;
            lblKeyState.ForeColor = SystemColors.GrayText;
            if (keyChecking) { lblKeyState.Text = L.T("Schlüssel wird bei Anthropic geprüft …"); return; }
            string typed = txtKey.Text.Trim(), cand = CandidateKey();
            if (cand != null && checkedResult != null && cand == checkedKey && CurModel() == checkedModel)
            {
                lblKeyState.Text = (checkedResult.Ok ? "✔ " : checkedResult.Offline ? "⚠ " : "✖ ") + checkedResult.Message;
                lblKeyState.ForeColor = checkedResult.Ok ? Color.FromArgb(20, 125, 45) : checkedResult.Offline ? Color.FromArgb(190, 105, 0) : Color.FromArgb(185, 30, 30);
                return;
            }
            string fmt = typed.Length > 0 ? Claude.FormatProblem(typed, false) : null;
            if (fmt != null) { lblKeyState.Text = "✖ " + fmt; lblKeyState.ForeColor = Color.FromArgb(185, 30, 30); return; }
            string s;
            if (typed.Length > 0) s = "Neuer Schlüssel wird nach dem Eingeben geprüft und beim Speichern verschlüsselt abgelegt.";
            else if (removeKey) s = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") != null
                ? "Gespeicherter Schlüssel wird entfernt – danach gilt die Umgebungsvariable ANTHROPIC_API_KEY."
                : "Gespeicherter Schlüssel wird entfernt – die KI-Kürzung ist dann nicht nutzbar.";
            else if (Settings.Get("KISchluessel", "").Length > 0) s = "Ein Schlüssel ist gespeichert (verschlüsselt für Ihr Windows-Konto).";
            else if (Claude.KeyFromEnvironment) s = "Verwendet wird die Umgebungsvariable ANTHROPIC_API_KEY.";
            else s = "Kein Schlüssel hinterlegt – die KI-Kürzung ist nicht nutzbar.";
            lblKeyState.Text = L.T(s);
        }

        static GroupBox Group(string title)
        {
            var g = new GroupBox();
            g.Text = L.T(title); g.AutoSize = true; g.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            g.Anchor = AnchorStyles.Left | AnchorStyles.Right; g.Margin = new Padding(0, 0, 0, 8); g.Padding = new Padding(8, 4, 8, 8);
            return g;
        }

        static TableLayoutPanel Table(GroupBox g, int columns)
        {
            var t = new TableLayoutPanel();
            t.ColumnCount = columns; t.AutoSize = true; t.AutoSizeMode = AutoSizeMode.GrowAndShrink; t.Dock = DockStyle.Top;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 2; i < columns; i++) t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            g.Controls.Add(t);
            return t;
        }

        void AddPathRow(TableLayoutPanel t, int row, string label, Control box, string hint, string browseTitle, bool withOpen)
        {
            var l = UiUtil.Lbl(label);
            box.Dock = DockStyle.Fill; box.Margin = new Padding(6, 4, 3, 3);
            UiUtil.Hint(tip, l, hint); UiUtil.Hint(tip, box, hint);
            var browse = UiUtil.Btn("Wählen…", delegate
            {
                using (var d = new FolderBrowserDialog())
                {
                    d.Description = L.T(browseTitle);
                    d.ShowNewFolderButton = true;
                    string cur = Settings.ResolveDir(box.Text, exeDir, "");
                    if (cur != null && box.Text.Trim().Length > 0 && Directory.Exists(cur)) d.SelectedPath = cur;
                    if (d.ShowDialog(this) == DialogResult.OK) box.Text = d.SelectedPath;
                }
            });
            UiUtil.Hint(tip, browse, "Ordner in einem Auswahlfenster wählen oder neu anlegen.");
            t.Controls.Add(l, 0, row);
            t.Controls.Add(box, 1, row);
            t.Controls.Add(browse, 2, row);
            if (withOpen)
            {
                var open = UiUtil.Btn("Öffnen", delegate
                {
                    string q = Settings.ResolveDir(box.Text, exeDir, "Quarantäne");
                    if (q != null && Directory.Exists(q)) try { System.Diagnostics.Process.Start("explorer.exe", "\"" + q + "\""); } catch (Exception) { }
                    else UiUtil.Box(this, L.T("Der Quarantäne-Ordner existiert noch nicht. Er wird angelegt, sobald zum ersten Mal etwas hineinverschoben wird:") + "\r\n\r\n" + (q ?? box.Text),
                        "Quarantäne-Ordner", MessageBoxButtons.OK, MessageBoxIcon.Information);
                });
                UiUtil.Hint(tip, open, "Öffnet den Quarantäne-Ordner im Explorer, um nachzusehen, was dorthin verschoben wurde.");
                t.Controls.Add(open, 3, row);
            }
            else t.SetColumnSpan(browse, 2);
        }

        void ShowAbbrCount()
        {
            List<AbbrEntry> on = Abbr.Load().Where(e => e.On).ToList();
            lblAbbrCount.Text = L.F("{0} Abkürzungen und {1} Wörter zum Weglassen eingeschaltet", on.Count(e => !e.Omit), on.Count(e => e.Omit));
        }

        void AddCheck(TableLayoutPanel t, int row, CheckBox c, string text, bool on, string hint)
        {
            c.Text = L.T(text); c.AutoSize = true; c.Checked = on; c.Margin = new Padding(6, 6, 3, 3);
            UiUtil.Hint(tip, c, hint);
            t.Controls.Add(c, 0, row);
            t.SetColumnSpan(c, t.ColumnCount);
        }

        void Apply()
        {
            if (Settings.ResolveDir(txtQuar.Text, exeDir, "Quarantäne") == null)
            {
                UiUtil.Box(this, "Der Quarantäne-Ordner ist nicht korrekt angegeben.", "Quarantäne-Ordner", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtQuar.Focus(); return;
            }
            if (txtCsv.Text.Trim().Length > 0 && Settings.ResolveDir(txtCsv.Text, exeDir, "") == null)
            {
                UiUtil.Box(this, "Der Ordner für die Ergebnisdateien ist nicht korrekt angegeben.", "Ergebnisdateien (CSV)", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtCsv.Focus(); return;
            }
            // neuer Schlüssel: erst prüfen, dann speichern
            string newKey = txtKey.Text.Trim();
            if (newKey.Length > 0)
            {
                string fmt = Claude.FormatProblem(newKey, true);
                if (fmt != null)
                {
                    UiUtil.Box(this, L.T("Der API-Schlüssel wurde nicht gespeichert:") + "\r\n\r\n" + fmt, "API-Schlüssel", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    txtKey.Focus(); txtKey.SelectAll(); return;
                }
                if (checkedResult == null || newKey != checkedKey || CurModel() != checkedModel)
                {
                    keyTimer.Stop();
                    btnOk.Enabled = false; UseWaitCursor = true;
                    CheckKeyAsync(newKey, delegate { btnOk.Enabled = true; UseWaitCursor = false; Apply(); });
                    return;
                }
                if (!checkedResult.Ok && checkedResult.Offline)
                {
                    if (UiUtil.Box(this, L.T("Der API-Schlüssel konnte nicht geprüft werden:") + "\r\n\r\n" + checkedResult.Message + "\r\n\r\n" + L.T("Trotzdem speichern?"),
                        "API-Schlüssel", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                }
                else if (!checkedResult.Ok)
                {
                    UiUtil.Box(this, L.T("Der API-Schlüssel wurde nicht gespeichert:") + "\r\n\r\n" + checkedResult.Message + "\r\n\r\n" +
                        L.T("Bitte den Schlüssel korrigieren – oder das Feld leeren, um den bisherigen zu behalten."), "API-Schlüssel", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    txtKey.Focus(); txtKey.SelectAll(); return;
                }
            }
            string code = L.Codes[Math.Max(0, cbLang.SelectedIndex)];
            LanguageChanged = code != L.Current;
            Settings.Set("Sprache", code);
            Settings.Set("Quarantaene", txtQuar.Text.Trim());
            MainForm.PushHistory(MainForm.QuarHistKey, txtQuar.Text.Trim());
            Settings.Set("QuarantaeneJeLauf", cbPerRun.Checked);
            Settings.Set("QuarantaeneHinweis", cbWarn.Checked);
            Settings.Set("QuarantaeneAufraeumen", cbClean.Checked);
            Settings.Set("Ergebnisordner", txtCsv.Text.Trim());
            NameChanged = numName.Value.ToString() != Settings.Get("VorgabeDateiname", "50");
            Settings.Set("VorgabeDateiname", numName.Value.ToString());
            Settings.Set("AlleFunktionen", cbAllFn.Checked);
            Settings.Set("Zugriffspruefung", cbDeep.Checked);
            Settings.Set("KIModell", Claude.Models[Math.Max(0, cbModel.SelectedIndex)]);
            Settings.Set("KIRueckfrage", cbAskAi.Checked);
            if (txtKey.Text.Trim().Length > 0) Claude.SaveKey(txtKey.Text);
            else if (removeKey) Claude.SaveKey("");
            Settings.Save();
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>Übersicht: Grenzen jedes Archivziels und welche davon das Programm als Grenzwert übernimmt.</summary>
    public class TargetInfoForm : Form
    {
        static string N(int v) { return v.ToString("N0"); }

        public TargetInfoForm(bool[] on, string[] names)
        {
            Text = L.T("Archivziele und ihre Grenzen");
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(1080, 420); MinimumSize = new Size(700, 300);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false;

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill; root.ColumnCount = 1; root.RowCount = 3; root.Padding = new Padding(10);
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var head = new Label();
            head.AutoSize = true; head.MaximumSize = new Size(1040, 0); head.Margin = new Padding(0, 0, 0, 8);
            head.Text = L.T("Fett: Diesen Wert übernimmt das Programm beim Ankreuzen des Ziels als Grenzwert. Bei mehreren angekreuzten Zielen gilt jeweils der strengste Wert.") + " " +
                        L.T("Normal: nur zur Information – geprüft wird dann mit dem eingestellten Wert.") + " " +
                        L.T("Blau hinterlegt: derzeit angekreuzte Ziele.");
            root.Controls.Add(head, 0, 0);

            var grid = new DataGridView();
            grid.Dock = DockStyle.Fill; grid.ReadOnly = true; grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false; grid.AllowUserToResizeRows = false;
            grid.RowHeadersVisible = false; grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect; grid.BackgroundColor = SystemColors.Window;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill; grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells; grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            foreach (string h in new[] { "Archivziel", "Max. Pfadlänge", "Max. Dateigröße", "Max. Dateiname", "Max. Ordnertiefe", "Elemente je Ordner" })
            {
                var c = new DataGridViewTextBoxColumn(); c.HeaderText = L.T(h); c.SortMode = DataGridViewColumnSortMode.NotSortable;
                grid.Columns.Add(c);
            }
            grid.Columns[0].FillWeight = 120;
            // "!" am Anfang = wird als Grenzwert übernommen (fett)
            string[][] rows =
            {
                new[] { "!" + N(400), "!250 GB", L.F("{0} Zeichen", N(255)), "–", L.F("{0} (Listenansichtsschwelle)", N(5000)) },
                new[] { L.F("unter {0} empfohlen", N(260)), "!2 TB", L.F("{0} Zeichen", N(255)), "–", "–" },
                new[] { "–", "!5 TB", "–", "!" + L.F("{0} in geteilten Ablagen, sonst {1}", N(20), N(100)), N(500000) },
                new[] { "–", "!50 GB", L.F("{0} Zeichen", N(255)), "–", "–" },
                new[] { "!" + N(259), "16 TB", L.F("{0} Zeichen", N(255)), "–", L.T("praktisch unbegrenzt") },
                new[] { "!" + L.F("{0} Bytes", N(1024)), L.T("praktisch unbegrenzt"), L.F("{0} Bytes (Umlaute zählen 2)", N(255)), "–", "–" },
                new[] { "!" + L.F("{0} Bytes", N(4096)), "16 TB", L.F("{0} Bytes (Umlaute zählen 2)", N(255)), "–", L.F("{0} Unterordner (ext3)", N(31998)) },
                new[] { "–", "!4 GB", L.F("{0} Zeichen", N(255)), "–", L.F("{0} Einträge", N(65534)) },
            };
            for (int i = 0; i < rows.Length && i < names.Length; i++)
            {
                int r = grid.Rows.Add();
                grid.Rows[r].Cells[0].Value = names[i];
                grid.Rows[r].Cells[0].Style.Font = new Font(Font, FontStyle.Bold);
                for (int k = 0; k < rows[i].Length; k++)
                {
                    string v = rows[i][k];
                    bool used = v.StartsWith("!");
                    grid.Rows[r].Cells[k + 1].Value = used ? v.Substring(1) : v;
                    grid.Rows[r].Cells[k + 1].Style.Font = new Font(Font, used ? FontStyle.Bold : FontStyle.Regular);
                    if (!used) grid.Rows[r].Cells[k + 1].Style.ForeColor = Color.FromArgb(90, 90, 90);
                }
                if (i < on.Length && on[i]) grid.Rows[r].DefaultCellStyle.BackColor = Color.FromArgb(214, 231, 250);
            }
            var lastRow = grid.Rows.Add();
            grid.Rows[lastRow].Cells[0].Value = L.T("ohne Ziel (Vorgabe)");
            grid.Rows[lastRow].Cells[0].Style.Font = new Font(Font, FontStyle.Italic);
            grid.Rows[lastRow].Cells[1].Value = N(400); grid.Rows[lastRow].Cells[2].Value = "250 GB";
            grid.Rows[lastRow].Cells[3].Value = L.T("Zahnrad (ab Werk 50)"); grid.Rows[lastRow].Cells[4].Value = N(100); grid.Rows[lastRow].Cells[5].Value = N(9999);
            grid.Rows[lastRow].DefaultCellStyle.ForeColor = Color.FromArgb(90, 90, 90);
            grid.ClearSelection();
            grid.SelectionChanged += delegate { grid.ClearSelection(); };
            root.Controls.Add(grid, 0, 1);

            var ok = UiUtil.Btn("Schließen", delegate { Close(); });
            ok.Anchor = AnchorStyles.Right; ok.Margin = new Padding(3, 8, 0, 0);
            root.Controls.Add(ok, 0, 2);
            CancelButton = ok;
            Controls.Add(root);
        }
    }

    /// <summary>Informationen zum Programm: Zweck, Funktionen, Autor, Nutzungsbedingungen, Haftungsausschluss.</summary>
    public class InfoForm : Form
    {
        /// <summary>Programmversion aus der csproj (&lt;Version&gt;), z. B. „1.3“ oder „1.3.1“ – eine Quelle für Titelleiste und Info-Fenster.</summary>
        public static readonly string Version = AppVersion();

        static string AppVersion()
        {
            var v = typeof(InfoForm).Assembly.GetName().Version;
            if (v == null) return "";
            return v.Build > 0 ? v.Major + "." + v.Minor + "." + v.Build : v.Major + "." + v.Minor;
        }
        readonly RichTextBox box = new RichTextBox();
        readonly Font fHead, fTitle, fSub;

        public InfoForm()
        {
            Text = L.T("Über CSS ArchiveManager");
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(860, 720); MinimumSize = new Size(560, 400);
            MinimizeBox = false; ShowInTaskbar = false;
            fHead = new Font(Font.FontFamily, 11f, FontStyle.Bold);
            fTitle = new Font(Font.FontFamily, 15f, FontStyle.Bold);
            fSub = new Font(Font, FontStyle.Bold);

            var layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill; layout.ColumnCount = 1; layout.RowCount = 2; layout.Padding = new Padding(10);
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            box.Dock = DockStyle.Fill; box.ReadOnly = true; box.BorderStyle = BorderStyle.None; box.BackColor = SystemColors.Window;
            box.DetectUrls = false; box.TabStop = false;
            var frame = new Panel();
            frame.Dock = DockStyle.Fill; frame.BorderStyle = BorderStyle.FixedSingle; frame.BackColor = SystemColors.Window; frame.Padding = new Padding(14, 10, 6, 6);
            frame.Controls.Add(box);
            layout.Controls.Add(frame, 0, 0);
            var close = UiUtil.Btn("Schließen", null); close.DialogResult = DialogResult.OK; close.Anchor = AnchorStyles.Right; close.Margin = new Padding(0, 8, 0, 0);
            layout.Controls.Add(close, 0, 1);
            Controls.Add(layout);
            AcceptButton = close; CancelButton = close;

            Line("CSS ArchiveManager", fTitle);
            Line(L.F("Version {0}", Version) + " · " + L.T("Dateien für Archivierung und Cloud bereinigen"), Font);

            Head("Zweck und Aufgabe");
            Para("CSS ArchiveManager bereitet Datenbestände auf die Archivierung vor – in der Cloud, auf einem NAS oder auf einem anderen Dateisystem. Über Jahre gewachsene Ordner enthalten Datenmüll, unzulässige Namen, überlange Pfade, übergroße und doppelte Dateien, leere oder zu tief verschachtelte Ordner, Dateien mit Kennwort oder Schäden und Verweise, die nach dem Umzug ins Leere zeigen. Beim Hochladen oder Kopieren führt das zu Fehlern, abgebrochenen Synchronisierungen oder unbemerkt fehlenden Dateien. Das Programm findet diese Probleme vorab, erklärt sie und behebt sie auf Wunsch. Mit einer Prüfsummenliste lässt sich anschließend nachweisen, dass das Archiv vollständig und unverändert am Ziel angekommen ist.");
            Para("Grundsatz: erst prüfen, dann ändern. Jede Änderung wird in einer Ergebnisdatei (CSV) protokolliert. Umbenennungen, Verschiebungen, Quarantäne und angepasste Verweise lassen sich zurücknehmen – endgültig gelöschte Dateien und Ordner nicht.");

            Head("Funktionen");
            Sub("Prüfen");
            Bullet("Einlesen & Auditieren (Knopf unter „Ordner wählen…“): zeigt alles, was am gewählten Archivziel Probleme macht – Datenmüll, unzulässige Namen, überlange Pfade und Namen, übergroße Dateien, überfüllte und zu tief verschachtelte Ordner, leere Ordner sowie nur online vorhandene Dateien (z. B. OneDrive-Platzhalter). Vorher klappen die Audit-Kriterien auf; gestartet wird mit „OK – Audit starten“. Ändert nichts.");
            Bullet("Zugriffsprüfung (Einstellung im Zahnradfenster): Das Audit öffnet zusätzlich jede Datei und jeden Ordner probeweise und meldet, was nicht mehr vorhanden, in Benutzung, nicht lesbar oder nicht änderbar ist. Langsamer; empfehlenswert vor größeren Änderungen.");
            Bullet("Prüfe auf geschützte oder beschädigte Dateien: findet Dateien mit Kennwort, verschlüsselte PDFs, beschädigte Office-Dateien und Dateien, deren Inhalt nicht zur Endung passt. Ändert nichts.");
            Bullet("Prüfe Verweise auf Dateien: listet Excel-Verknüpfungen, Hyperlinks und Verknüpfungen (.lnk, .url) auf und repariert auf Wunsch Verweise, die ins Leere zeigen.");
            Sub("Bereinigen");
            Bullet("Entferne Datenmüll: verschiebt Sperr-, Temp- und Systemdateien in die Quarantäne oder löscht sie endgültig.");
            Bullet("Entferne leere Ordner: verschiebt Ordner ohne Inhalt in die Quarantäne oder löscht sie endgültig.");
            Bullet("Finde inhaltlich gleiche Dateien: findet Duplikate per SHA-256. Je Gruppe legen Sie fest, welche Datei bleibt – von Hand oder nach Regel (älteste, neueste, kürzester Pfad); die übrigen kommen in die Quarantäne oder werden endgültig gelöscht.");
            Bullet("Bearbeite übergroße Dateien: löscht oder verschiebt Dateien, die für das Archivziel zu groß sind.");
            Sub("Umbenennen");
            Bullet("Repariere Namen: ersetzt unzulässige Zeichen, löst reservierte und doppelte Namen auf und vereinheitlicht die Umlaut-Kodierung.");
            Bullet("Ändere überlange Pfade: kürzt Ordner- und Dateinamen, bis der Pfad zur Grenze des Archivziels passt.");
            Bullet("Ändere überlange Dateinamen: kürzt Dateinamen sinnerhaltend auf die eingestellte Länge.");
            Bullet("Abkürzungen (Link „Abkürzungen…“ neben der Funktion, Zahnrad oder Vorschlagsfenster): Liste der Abkürzungen und der Wörter, die beim Kürzen zu langer Namen ersatzlos wegfallen dürfen (Art „weglassen“, z. B. „der“, „und“ – der Name behält dabei mindestens 6 Zeichen). Ansehen, suchen, ändern, ein- und ausschalten, importieren, exportieren und ausprobieren. Im Vorschlagsfenster legt die rechte Maustaste auf einem Vorschlag direkt eine Abkürzung an; danach werden alle Vorschläge neu berechnet, von Hand geänderte Namen und Häkchen bleiben.");
            Bullet("Ideenspeicher (Registerkarte „Ideen“ im Fenster „Abkürzungen“): Nach jedem Einlesen zählt das Programm die langen Wörter (ab 8 Buchstaben) aller eingelesenen Ordner und zeigt, welche am häufigsten in zu langen Namen stecken. Vorschlag eintragen oder von Claude holen (gesendet werden nur die Wörter und die eingeschalteten Abkürzungen als Vorbild), dann übernehmen, weglassen oder verwerfen. Die Zählungen liegen je Windows-Benutzer im lokalen Anwendungsdatenordner; „Gezählte Ordner…“ zeigt sie und nimmt einzelne heraus.");
            Bullet("Verweise in Dokumenten mit anpassen: beim Umbenennen werden Verknüpfungen und Hyperlinks auf die neuen Namen umgestellt.");
            Bullet("Mit KI kürzen (Claude): Namen, die die Regeln nur durch Abschneiden kürzen könnten, kürzt auf Wunsch Claude von Anthropic sinnerhaltend. Gesendet werden – je nach Einstellung mit Rückfrage (Zahnrad) – nur die Namen, der jeweilige Ordnername und die eingeschalteten Abkürzungen; jeder Vorschlag wird geprüft und in der Vorschau gekennzeichnet. Benötigt einen eigenen API-Schlüssel (Zahnrad).");
            Bullet("Vorschläge prüfen: Die Spalte „Herkunft“ zeigt, woher jeder neue Name stammt – „KI“ (Claude), „Regeln“ (Abkürzungsliste, Datum, Füllwörter usw.), „Abgeschnitten“ (nach den Regeln noch zu lang) oder „Von Hand“. Der Mauszeiger auf der Zelle zeigt die Einzelheiten; die Herkunft steht auch in der Ergebnisdatei.");
            Sub("Nachweis");
            Bullet("Erstelle Prüfsummenliste / Prüfe gegen Prüfsummenliste: weist nach, dass das Archiv am Ziel vollständig und unverändert angekommen ist.");
            Sub("Zurücknehmen");
            Bullet("Rückgängig: nimmt Umbenennungen, Verschiebungen, Quarantäne und angepasste Verweise eines früheren Laufs anhand der Ergebnisdatei zurück.");

            Head("Bedienung");
            Bullet("Audit-Kriterien: Archivziele, Grenzwerte, Ablageordner und Profil sind zugeklappt; die Zeile zeigt nur die geltenden Werte. „Einlesen & Auditieren“ klappt sie zur Bestätigung auf, „Ändern…“ zum Anpassen ohne neues Audit; „Abbrechen“ stellt den vorherigen Stand wieder her.");
            Bullet("Profile: Archivziele und Grenzwerte unter einem Namen speichern („⋯“) und durch Auswählen wieder laden.");
            Bullet("Grenzwerte: Neben jedem Wert steht, woher er kommt (← Archivziel, Vorgabe oder manuell). Von Hand geänderte Werte sind gelb markiert, ↺ stellt den berechneten Wert wieder her. „ⓘ Übersicht“ zeigt die Grenzen aller Archivziele.");
            Bullet("Funktionsauswahl: Zunächst stehen nur die häufig gebrauchten Funktionen da; „Weitere Funktionen anzeigen…“ blendet alle nach Aufgaben gruppiert ein (dauerhaft: Zahnrad). Neben dem Startknopf steht, ob die Funktion etwas ändert.");
            Bullet("Endgültig löschen: Wo Dateien oder Ordner entfernt werden, können sie statt in die Quarantäne auch endgültig gelöscht werden (Option „Endgültig löschen“). Das lässt sich nicht zurücknehmen.");
            Bullet("Schnellaktion: Wird links in der Übersicht z. B. „Überlanger Dateiname“ gewählt, erscheint oben ein Knopf, der genau diese Befunde bearbeitet.");
            Bullet("Befundliste: Markierte Dateien und Ordner lassen sich über die rechte Maustaste in Quarantäne verschieben (Entf), endgültig löschen (Umschalt+Entf), reparieren oder kürzen.");
            Bullet("Auswahl in der Liste: Das Kästchen vor „Name“ wählt eine Zeile aus oder ab, ohne die übrige Auswahl aufzuheben (Umschalt: alle Zeilen bis dahin, Leertaste: aktuelle Zeile). Das Kästchen in der Überschrift wählt alle angezeigten Zeilen aus oder ab. Die Befehle der rechten Maustaste gelten für die ausgewählten Zeilen.");
            Bullet("Gespeicherte Befundliste: Das Ergebnis des Audits wird je Ordner gespeichert und ist nach einem Neustart sofort wieder da; Änderungen werden darin fortgeschrieben.");
            Bullet("Ergebnisdatei: Der Dateiname in der Statuszeile ist anklickbar und öffnet die Datei; die rechte Maustaste bietet „Im Ordner anzeigen“ und „Pfad kopieren“.");
            Bullet("Grenzwerte nachträglich ändern: Werden Grenzwerte, Archivziele oder der Ablageordner geändert, bewertet das Programm die Befundliste sofort neu – ohne den Ordner noch einmal zu lesen. Filter und Sortierung bleiben erhalten.");
            Bullet("Zahnrad (oben in der Titelleiste, neben ⓘ): Sprache, Zugriffsprüfung beim Audit, Quarantäne-Ordner und sein Verhalten, Vorgabe für „Max. Dateiname“, „Alle Funktionen immer anzeigen“, API-Schlüssel (wird beim Eingeben und Speichern bei Anthropic geprüft) und Modell für die KI-Kürzung sowie der Ordner für die Ergebnisdateien.");

            Head("Autor");
            Para("cyberknud");

            Head("Nutzungsbedingungen");
            Para("Dieses Programm ist kostenlos (Freeware). Es darf privat und geschäftlich ohne Einschränkung genutzt und frei weitergegeben werden.");

            Head("Haftungsausschluss");
            Para("Das Programm wird unentgeltlich und ohne Mängelgewähr zur Verfügung gestellt, so wie es ist. Der Autor übernimmt keine Gewähr dafür, dass es fehlerfrei arbeitet, für einen bestimmten Zweck geeignet ist oder alle Probleme eines Datenbestands erkennt.");
            Para("Das Programm verändert, verschiebt und löscht Dateien. Die Nutzung erfolgt auf eigene Verantwortung. Legen Sie vor jeder Änderung eine vollständige, geprüfte Datensicherung an.");
            Para("Der Autor haftet nur bei Vorsatz und grober Fahrlässigkeit. Im Übrigen ist die Haftung – insbesondere für Datenverlust, Betriebsunterbrechung, entgangenen Gewinn und Folgeschäden – ausgeschlossen, soweit das gesetzlich zulässig ist. Zwingende gesetzliche Haftung, etwa für Schäden aus der Verletzung von Leben, Körper oder Gesundheit oder nach dem Produkthaftungsgesetz, bleibt unberührt.");
            Para("Maßgeblich ist die deutsche Fassung dieses Haftungsausschlusses; Übersetzungen dienen nur dem Verständnis.");
            Para("Genannte Produktnamen sind Marken ihrer jeweiligen Inhaber. Die im Programm angegebenen Grenzwerte beruhen auf Herstellerangaben zum Zeitpunkt der Erstellung und können sich ändern.");

            box.Select(0, 0);
        }

        void Append(string text, Font f)
        {
            box.SelectionStart = box.TextLength; box.SelectionLength = 0;
            box.SelectionFont = f;
            box.AppendText(text);
        }

        void Line(string text, Font f) { Append(text + "\n", f); }
        void Head(string de) { Append("\n" + L.T(de) + "\n", fHead); }
        void Sub(string de) { Append(L.T(de) + "\n", fSub); }
        void Para(string de) { Append(L.T(de) + "\n", Font); }
        void Bullet(string de) { Append("•  " + L.T(de) + "\n", Font); }
    }
}
