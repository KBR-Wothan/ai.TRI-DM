using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ToxArchiv
{
    public enum Fn { Deep, Toxic, Delete, Repair, Paths, Names, Big, Content, Refs, Dups, Empty, Manifest, Verify }

    public class MainForm : CaptionForm
    {
        /// <summary>Zu bearbeitender Ordner: frei eintippbar, die Liste bietet die zuletzt eingelesenen Ordner an.</summary>
        readonly ComboBox txtPath = new ComboBox();
        readonly Label lblState = new Label();
        readonly CheckBox cbOne = new CheckBox(), cbDrop = new CheckBox(), cbGoogle = new CheckBox(), cbICloud = new CheckBox();
        readonly CheckBox cbWin = new CheckBox(), cbMac = new CheckBox(), cbLinux = new CheckBox(), cbFat = new CheckBox();
        readonly CheckBox cbImmediate =new CheckBox(), cbPermanent = new CheckBox(), cbZero = new CheckBox();
        readonly CheckBox cbRefs = new CheckBox(), cbOnline = new CheckBox(), cbAi = new CheckBox();
        readonly NumericUpDown numDepth = new NumericUpDown();
        readonly ComboBox cmbProfile = new ComboBox();
        bool applyingProfile;
        /// <summary>Ablageordner am Ziel – Auswahlfeld wie „Profil“ (gleicher Kasten), Liste = zuletzt verwendete Ablageordner.</summary>
        readonly ComboBox txtPrefix = new ComboBox();
        /// <summary>Funktionsauswahl, die je Funktion passenden Optionen und der Knopf „Ausführen“.</summary>
        readonly ComboBox cmbFn = new ComboBox();
        Button btnRun;
        internal const int HistMax = 10;
        internal const string QuarHistKey = "QuarantaeneVerlauf", PathHistKey = "OrdnerVerlauf", PrefixHistKey = "AblageVerlauf";
        readonly NumericUpDown numPath = new NumericUpDown(), numName = new NumericUpDown(), numSize = new NumericUpDown(), numItems = new NumericUpDown();
        readonly List<Control> fnButtons = new List<Control>();
        /// <summary>„Ordner wählen…“ (Bereich ①) und „Einlesen &amp; Auditieren“ (Bereich ②) stehen bündig untereinander und sind gleich breit.</summary>
        Button btnChoose;
        readonly Button btnCancel;
        readonly Label lblSummary = new Label();
        /// <summary>Statuszeile; der Name einer gerade gespeicherten Ergebnisdatei ist darin anklickbar.</summary>
        readonly LinkLabel lblStatus = new LinkLabel();
        string statusFile, statusLinkName;
        int statusLinkStart = -1;
        bool settingStatus;
        // Bereich ② Audit-Kriterien: zugeklappt nur eine Zusammenfassung, aufgeklappt Ziele, Grenzwerte und Bestätigung
        SectionPanel sec2;
        Control critTargets, critLims;
        FlowLayoutPanel critSum, critBtns;
        Button btnAudit, btnCritOk, btnCritApply;
        readonly Label lblCritNote = new Label(), lblSumTargets = new Label(), lblSumPrefix = new Label(), lblSumProfile = new Label(), lblSumDeep = new Label(), lblSumNote = new Label();
        LinkLabel lnkCritEdit;
        readonly LinkLabel lnkAbbr = new LinkLabel();
        /// <summary>critOpen: aufgeklappt. critAudit: über „Audit“ geöffnet (OK startet das Audit). critSnapshot: Stand beim Aufklappen für „Abbrechen“.</summary>
        bool critOpen, critAudit;
        string critSnapshot, critSnapshotProfile;
        readonly ProgressBar bar = new ProgressBar();
        readonly DataGridView gridSum;
        readonly RecView view = new RecView();
        readonly System.Windows.Forms.Timer valTimer = new System.Windows.Forms.Timer(), uiTimer = new System.Windows.Forms.Timer();
        readonly ToolTip tip = UiUtil.Tip();
        Font boldFont, italicFont;
        Label lblPrefix;
        Button btnQuick;
        readonly Label lblLimitNote = new Label(), lblBadge = new Label(), lblFnDesc = new Label(), lblStart = new Label();
        List<Rec> quickRecs;
        int quickKind;

        Control T(Control c, string hint) { UiUtil.Hint(tip, c, hint); return c; }

        PathCheck check;
        string checkedText;
        int valSeq;
        bool busy, sumLoading;
        Progress progress = new Progress();
        Scanner scan;
        string scanKey, scanRoot;
        List<Rec> shown;
        bool scanStale = true, scanDeep;
        /// <summary>Zeitpunkt des Einlesens; scanCached = Liste stammt aus dem Speicher und wurde noch nicht bestätigt.</summary>
        DateTime scanTime;
        bool scanCached;
        /// <summary>Grenzwerte und Ziele, mit denen die aktuelle Befundliste entstanden ist (für das Fortschreiben nach Aktionen).</summary>
        Options scanOpt;
        /// <summary>Gespeicherte Befundliste des eingetragenen Ordners (auch wenn sie wegen anderer Grenzwerte nicht angezeigt wird).</summary>
        CachedScan cached;
        string lastCsv;
        readonly string exeDir = Application.StartupPath;

        /// <summary>Sicherung: Warteschlange (ein Lauf zur Zeit), Bereich „Sichern“ und die Umschaltung [ Prüfen | Sichern ].
        /// Die Statuszeile ist gemeinsam: Läuft oder wartet eine Sicherung, zeigt sie deren Fortschritt, und „Abbrechen“ bricht
        /// den laufenden Lauf ab. Prüf-Funktionen und Läufe schließen sich gegenseitig aus (Meldung statt stiller Sperre).</summary>
        readonly BackupQueue backupQueue = new BackupQueue();
        readonly BackupView backupView;
        readonly ViewSwitch viewSwitch;
        readonly Control checkPanel, mainPanel;
        /// <summary>backupShown: die Statuszeile zeigt gerade die Sicherung. closeAfterBackup: Fenster schließen, sobald der
        /// abgebrochene Lauf zu Ende ist. backupCancelled: für diesen Eintrag wurde „Abbrechen“ gedrückt.</summary>
        bool backupShown, closeAfterBackup;
        QueueItem backupCancelled;
        string backupResult;

        public string AutoPath, ShotFile, ShotDialog;

        static void SaveShot(Form f, string file)
        {
            // Hauptfenster mit eigener Titelleiste: so aufnehmen, wie Windows es darstellt – nur dieses Fenster, nie der Bildschirm
            if (f is CaptionForm && PrintOwnWindow(f, file)) return;
            using (var bmp = new Bitmap(f.ClientSize.Width, f.ClientSize.Height))
            {
                f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.ClientSize));
                bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        /// <summary>Dialog mit Windows-Titelleiste vollständig aufnehmen: DrawToBitmap zeichnet den Rahmen mit, daher ein Bild
        /// in Fenstergröße (mit ClientSize fehlte unten die Knopfleiste). Nur dieses Fenster, nie der Bildschirm.</summary>
        static void SaveDialogShot(Form f, string file)
        {
            using (var bmp = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
                bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, int flags);

        static bool PrintOwnWindow(Form f, string file)
        {
            try
            {
                Rectangle b = f.Bounds;
                using (var full = new Bitmap(b.Width, b.Height))
                {
                    using (Graphics g = Graphics.FromImage(full))
                    {
                        IntPtr hdc = g.GetHdc();
                        bool ok;
                        try { ok = PrintWindow(f.Handle, hdc, 2); }   // PW_RENDERFULLCONTENT
                        finally { g.ReleaseHdc(hdc); }
                        if (!ok) return false;
                    }
                    Point o = f.PointToScreen(Point.Empty);
                    var crop = new Rectangle(o.X - b.X, o.Y - b.Y, f.ClientSize.Width, f.ClientSize.Height);
                    using (Bitmap c = full.Clone(crop, full.PixelFormat)) c.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                }
                return true;
            }
            catch (Exception) { return false; }
        }

        public MainForm()
        {
            Text = "CSS ArchiveManager " + InfoForm.Version + " – " + L.T("Dateien für Archivierung und Cloud bereinigen");
            Engine.CleanupQuarantine = Settings.GetBool("QuarantaeneAufraeumen", true);
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(1500, 880);
            MinimumSize = new Size(900, 560);
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;

            boldFont = new Font(Font, FontStyle.Bold);
            italicFont = new Font(Font, FontStyle.Italic);
            // Oben die Umschaltung [ Prüfen | Sichern ], darunter der gewählte Bereich, unten die gemeinsame Statuszeile.
            // „Prüfen“ (root) enthält die bisherigen Zeilen unverändert: ①②③, Zusammenfassung, Übersicht und Ergebnisliste.
            var outer = new TableLayoutPanel();
            outer.Dock = DockStyle.Fill; outer.ColumnCount = 1; outer.RowCount = 3; outer.Padding = new Padding(8);
            outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill; root.ColumnCount = 1; root.RowCount = 5; root.Padding = new Padding(0); root.Margin = new Padding(0);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 5; i++) root.RowStyles.Add(i == 4 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));

            // Schrittbeschriftungen links – gleich breit, damit die drei Bereiche bündig stehen
            Label step1 = StepLabel("① Archivdaten"), step2 = StepLabel("② Audit-Kriterien"), step3 = StepLabel("③ Funktion");
            int stepW = new[] { step1, step2, step3 }.Max(l => l.PreferredWidth) + 6;
            foreach (Label l in new[] { step1, step2, step3 }) l.MinimumSize = new Size(stepW, 0);

            // --- Titelleiste: Einstellungen und Info neben den Fensterknöpfen ---
            var btnGear = Caption.AddButton(CaptionButton.Settings, delegate { OpenSettings(); });
            var btnInfo = Caption.AddButton(CaptionButton.Info, delegate { using (var f = new InfoForm()) f.ShowDialog(this); });
            T(btnGear, "Einstellungen: Sprache, Zugriffsprüfung beim Audit, Quarantäne-Ordner und sein Verhalten, Vorgaben, KI-Schlüssel und Ordner für die Ergebnisdateien.");
            T(btnInfo, "Über dieses Programm: Zweck, Funktionen, Autor, Nutzungsbedingungen und Haftungsausschluss.");
            fnButtons.Add(btnGear);

            // --- Bereich ①: Archivdaten ---
            btnAudit = UiUtil.Btn("Einlesen & Auditieren", delegate { OnAuditClick(); });
            btnAudit.Font = boldFont; btnAudit.UseMnemonic = false;
            T(btnAudit, "Liest den Ordner neu ein und zeigt alles, was am Archivziel Probleme macht: Datenmüll, unzulässige Namen, überlange Pfade und Namen, übergroße Dateien, überfüllte und zu tief verschachtelte Ordner, leere Ordner, nur online vorhandene Dateien. Ändert nichts.\n\n" +
                "Zuerst klappen die Audit-Kriterien auf (Archivziele und Grenzwerte); mit „OK – Audit starten“ geht es los.");
            fnButtons.Add(btnAudit);
            txtPath.Margin = new Padding(3, 4, 3, 3);
            txtPath.DropDownStyle = ComboBoxStyle.DropDown;
            txtPath.MaxDropDownItems = HistMax;
            LoadHistory(txtPath, PathHistKey, Settings.Get("LetzterOrdner", ""));
            txtPath.Text = "";
            txtPath.AllowDrop = true;
            txtPath.DragEnter += OnDragEnter;
            txtPath.DragDrop += OnDragDrop;
            txtPath.TextChanged += delegate { if (check != null && txtPath.Text == checkedText) return; check = null; SetState(null, true); valTimer.Stop(); valTimer.Start(); };
            lblState.AutoSize = false; lblState.Size = new Size(34, 26); lblState.TextAlign = ContentAlignment.MiddleCenter;
            lblState.Font = new Font("Segoe UI Symbol", 13f, FontStyle.Bold); lblState.Margin = new Padding(3, 1, 3, 0);
            lblState.Click += delegate { ShowPathDetails(); };
            string pathHint = "Der Ordner, der geprüft und bereinigt wird, samt allen Unterordnern. Eintippen, einfügen, aus dem Explorer hierher ziehen oder über „Ordner wählen…“ auswählen. Auch Netzwerkpfade (\\\\Server\\Freigabe) sind möglich. Über den Pfeil rechts im Feld lassen sich die zuletzt eingelesenen zehn Ordner auswählen.";
            T(step1, pathHint); T(txtPath, pathHint);
            btnChoose = UiUtil.Btn("Ordner wählen…", delegate
            {
                using (var d = new FolderBrowserDialog())
                {
                    d.Description = L.T("Ordner wählen, der geprüft und bereinigt werden soll");
                    d.ShowNewFolderButton = false;
                    if (d.ShowDialog(this) == DialogResult.OK) txtPath.Text = d.SelectedPath;
                }
            });
            T(btnChoose, "Den zu bearbeitenden Ordner in einem Auswahlfenster wählen.");
            var sec1 = Section(step1, txtPath);
            sec1.SetSide(lblState, btnChoose, MidColW, SideColW);
            root.Controls.Add(sec1, 0, 0);

            // Der Quarantäne-Ordner wird im Zahnradfenster (Einstellungen) festgelegt.

            // --- Bereich ②: Archivziele, Grenzwerte, Profil – bündig unter dem Pfadfeld, Knopf „Einlesen & Auditieren“ unter „Ordner wählen…“ ---
            var targets = new CellFlow { Uniform = c => c is CheckBox };
            AddCheck(targets, cbOne, "OneDrive/SharePoint", true,
                "OneDrive / SharePoint (Microsoft 365):\n" +
                "• Datei höchstens 250 GB\n" +
                "• Gesamter Pfad einschließlich Dateiname höchstens 400 Zeichen, jeder einzelne Ordner- oder Dateiname höchstens 255\n" +
                "• Verbotene Zeichen: \" * : < > ? / \\ | sowie Leerzeichen am Anfang oder Ende des Namens\n" +
                "• Gesperrte Namen: .lock, CON, PRN, AUX, NUL, COM0–COM9, LPT0–LPT9, desktop.ini, _vti_ im Namen, ~$ am Anfang\n" +
                "• SharePoint: Ab 5.000 Elementen in einem Ordner greift die Listenansichtsschwelle – Sortieren, Filtern und manche Ansichten funktionieren dann nicht mehr\n" +
                "Achtung: Explorer und Office-Programme unter Windows kommen oft nur mit 260 Zeichen zurecht, auch wenn OneDrive 400 erlaubt.");
            AddCheck(targets, cbDrop, "Dropbox", false,
                "Dropbox:\n" +
                "• Datei höchstens 2 TB über die Desktop-App; im Browser sind Uploads über 375 GB unzuverlässig\n" +
                "• Dropbox empfiehlt Pfade unter 260 Zeichen\n" +
                "• Dateien mit < > : \" | ? * im Namen oder mit Leerzeichen bzw. Punkt am Namensende werden auf Windows-Rechnern nicht synchronisiert\n" +
                "• Groß-/Kleinschreibung wird nicht unterschieden: Brief.txt und brief.txt gelten als Konflikt");
            AddCheck(targets, cbGoogle, "Google Drive", false,
                "Google Drive:\n" +
                "• Datei höchstens 5 TB\n" +
                "• Höchstens 750 GB Upload pro Tag und Nutzer – ein großes Archiv braucht daher mehrere Tage\n" +
                "• Ein Ordner darf höchstens 500.000 Elemente direkt enthalten\n" +
                "• Verschachtelung: höchstens 100 Ordnerebenen in „Meine Ablage“, in geteilten Ablagen nur 20\n" +
                "• Geteilte Ablage insgesamt: je nach Stand der Google-Angaben 400.000 bis 500.000 Elemente\n" +
                "Tageslimit und Ebenentiefe prüft dieses Programm nicht.");
            AddCheck(targets, cbICloud, "iCloud Drive", false,
                "iCloud Drive:\n" +
                "• Datei höchstens 50 GB (beim Hochladen über iCloud.com im Browser nur 10 GB)\n" +
                "• Namen mit Punkt am Anfang gelten als versteckt und werden nicht synchronisiert\n" +
                "• Groß-/Kleinschreibung wird nicht unterschieden");
            AddCheck(targets, cbWin, "Windows (NTFS/exFAT)", false,
                "Windows mit NTFS oder exFAT:\n" +
                "• Klassische Pfadgrenze MAX_PATH: 260 Zeichen einschließlich Laufwerk und Abschlusszeichen, nutzbar also 259. Längere Pfade (bis 32.767 Zeichen) funktionieren nur, wenn sie in Windows freigeschaltet sind und das jeweilige Programm sie unterstützt – der Explorer und viele Anwendungen tun das nicht.\n" +
                "• Ordner- oder Dateiname höchstens 255 Zeichen\n" +
                "• Verbotene Zeichen: \\ / : * ? \" < > | und Steuerzeichen; Namen dürfen nicht auf Leerzeichen oder Punkt enden\n" +
                "• Reservierte Namen: CON, PRN, AUX, NUL, COM1–COM9, LPT1–LPT9, auch mit Endung (CON.txt)\n" +
                "• Dateigröße: NTFS 16 TB und mehr, exFAT praktisch unbegrenzt\n" +
                "Ankreuzen setzt die Pfadgrenze auf 259. Die Namensregeln von Windows werden ohnehin immer geprüft.");
            AddCheck(targets, cbMac, "macOS (APFS)", false,
                "macOS mit APFS:\n" +
                "• Name höchstens 255 Bytes in UTF-8. Umlaute und ß belegen 2 Bytes, viele Sonderzeichen 3, Emojis 4 – ein Name aus 130 Umlauten ist also schon zu lang.\n" +
                "• Pfad höchstens 1.024 Bytes (PATH_MAX)\n" +
                "• Groß-/Kleinschreibung wird standardmäßig nicht unterschieden\n" +
                "• Der Doppelpunkt ist im Namen nicht erlaubt\n" +
                "• Dateigröße praktisch unbegrenzt\n" +
                "Ankreuzen schaltet die Prüfung „Name über 255 Bytes“ ein und begrenzt die Pfadlänge auf 1.024.");
            AddCheck(targets, cbLinux, "Linux (ext4 u. a.)", false,
                "Linux mit ext4, XFS oder Btrfs:\n" +
                "• Name höchstens 255 Bytes in UTF-8 (Umlaute zählen 2 Bytes)\n" +
                "• Pfad höchstens 4.096 Bytes (PATH_MAX)\n" +
                "• Verboten sind nur der Schrägstrich / und das Nullzeichen\n" +
                "• Groß-/Kleinschreibung WIRD unterschieden: Brief.txt und brief.txt sind zwei verschiedene Dateien\n" +
                "• Dateigröße bei ext4 bis 16 TB\n" +
                "• Ältere Systeme mit ext3 (auch manche NAS): höchstens 31.998 Unterordner je Ordner\n" +
                "Ankreuzen schaltet die Prüfung „Name über 255 Bytes“ ein.");
            AddCheck(targets, cbFat, "FAT32 (USB-Stick)", false,
                "FAT32 (ältere USB-Sticks, SD-Karten bis 32 GB, viele Geräte wie Fernseher, Kameras, Autoradios):\n" +
                "• Datei höchstens 4 GB minus 1 Byte (4.294.967.295 Bytes) – eine größere Datei lässt sich gar nicht kopieren\n" +
                "• Höchstens 65.534 Einträge je Ordner. Lange Dateinamen belegen mehrere Einträge (einer je 13 Zeichen plus einer für den Kurznamen); bei Namen mit 30 bis 50 Zeichen ist daher schon bei rund 13.000 bis 20.000 Dateien Schluss.\n" +
                "• Name höchstens 255 Zeichen; Groß-/Kleinschreibung wird nicht unterschieden\n" +
                "Ankreuzen setzt die Größengrenze auf 4 GB. exFAT hat diese Grenzen nicht.");
            foreach (CheckBox c in TargetBoxes()) c.Margin = new Padding(3, 5, 10, 3);
            var btnTargets = UiUtil.Btn("ⓘ Übersicht", delegate { ShowTargetInfo(); });
            T(btnTargets, "Zeigt in einer Tabelle, welche Grenzen jedes Archivziel hat und welche davon das Programm als Grenzwert übernimmt.");
            targets.Controls.Add(btnTargets);
            // Profile: Auswahlfeld direkt unter „Ablageordner am Ziel“ (gleiche Spalten, gleicher Kasten), Speichern und Löschen im Menü daneben
            cmbProfile.DropDownStyle = ComboBoxStyle.DropDown; cmbProfile.Margin = new Padding(3, 4, 3, 3);
            string profHint = "Speichert die angekreuzten Archivziele und alle Grenzwerte unter einem Namen, z. B. „SharePoint-Projektablage“ oder „USB-Stick Kunde“. Namen eintippen und über „⋯“ speichern; ein gespeichertes Profil wird durch Auswählen sofort geladen. Das zuletzt geladene Profil gilt auch beim nächsten Programmstart.";
            var lblProfile = UiUtil.Lbl("Profil:");
            UiUtil.Hint(tip, lblProfile, profHint); UiUtil.Hint(tip, cmbProfile, profHint);
            var profMenu = new ContextMenuStrip();
            profMenu.Items.Add(L.T("Unter dem eingetragenen Namen speichern"), null, delegate { SaveProfile(); });
            profMenu.Items.Add(L.T("Gewähltes Profil löschen"), null, delegate { DeleteProfile(); });
            var btnProf = UiUtil.Btn("⋯", null);
            btnProf.Margin = new Padding(2, 3, 0, 3); btnProf.Padding = new Padding(1, 0, 1, 0);
            btnProf.Click += delegate { profMenu.Show(btnProf, new Point(0, btnProf.Height)); };
            T(btnProf, "Profil speichern oder löschen.");
            cmbProfile.SelectionChangeCommitted += delegate { BeginInvoke((Action)delegate { LoadProfile(cmbProfile.Text); }); };
            FillProfiles();

            var lims = new FieldGrid();
            limPath = AddLimit(lims, "Max. Pfadlänge:", numPath, 50, 32000, 400,
                "Längster erlaubter Pfad in Zeichen. Technische Grenzen der Ziele:\n" +
                "• Windows-Explorer und Office: 259 (MAX_PATH 260 abzüglich Abschlusszeichen)\n" +
                "• Dropbox: Empfehlung unter 260\n" +
                "• OneDrive/SharePoint: 400 einschließlich Dateiname\n" +
                "• macOS: 1.024 Bytes, Linux: 4.096 Bytes\n" +
                "Gemessen wird ab dem zu bearbeitenden Ordner (ohne Laufwerk), dazu kommt die Länge von „Ablageordner am Ziel“. Längere Pfade werden als „Überlanger Pfad“ gemeldet; die Funktion „Ändere überlange Pfade“ kürzt auf diesen Wert.");
            limName = AddLimit(lims, "Max. Dateiname:", numName, 8, 255, Math.Max(8, Math.Min(255, NameDefault())),
                "Längster erlaubter Dateiname in Zeichen, ohne Dateiendung.\n" +
                "Technisch erlauben fast alle Systeme 255: NTFS, exFAT, FAT32 und OneDrive 255 Zeichen, macOS und Linux 255 Bytes (Umlaute zählen dort 2).\n" +
                "Der Vorgabewert (ab Werk 50, änderbar unter dem Zahnrad) ist deshalb keine technische Grenze, sondern ein Praxiswert: Die Namen bleiben in Explorer und Dateidialogen vollständig lesbar, und bei vier Ordnerebenen mit je 40 Zeichen plus einem Dateinamen mit 50 Zeichen bleibt der Gesamtpfad unter 259 Zeichen.\n" +
                "Längere Namen werden als „Überlanger Dateiname“ gemeldet; die Funktion „Ändere überlange Dateinamen“ kürzt auf diesen Wert.");
            limSize = AddLimit(lims, "Max. Dateigröße (GB):", numSize, 1, 100000, 250,
                "Größte erlaubte Datei in Gigabyte. Grenzen der Ziele:\n" +
                "• FAT32: 4 GB\n" +
                "• iCloud Drive: 50 GB\n" +
                "• OneDrive/SharePoint: 250 GB\n" +
                "• Dropbox: 2 TB (2.048 GB)\n" +
                "• Google Drive: 5 TB (5.120 GB), dazu 750 GB Upload pro Tag\n" +
                "• NTFS, exFAT, APFS, ext4: 16 TB und mehr\n" +
                "Größere Dateien werden als „Übergroße Datei“ gemeldet und lassen sich mit der Funktion „Bearbeite übergroße Dateien“ löschen oder verschieben.");
            limItems = AddLimit(lims, "Max. Elemente je Ordner:", numItems, 10, 10000000, 9999,
                "Wie viele Dateien und Unterordner direkt in einem Ordner liegen dürfen (Unterordner-Inhalte zählen nicht mit). Hintergrund:\n" +
                "• SharePoint/OneDrive: Ab 5.000 Elementen greift die Listenansichtsschwelle – Sortieren, Filtern und manche Ansichten funktionieren nicht mehr\n" +
                "• FAT32: höchstens 65.534 Einträge je Ordner, mit langen Dateinamen oft nur 13.000 bis 20.000 Dateien\n" +
                "• ext3 (ältere Linux- und NAS-Systeme): höchstens 31.998 Unterordner je Ordner\n" +
                "• Google Drive: höchstens 500.000 Elemente je Ordner\n" +
                "• exFAT: rund 2,7 Mio., NTFS: über 4 Mrd. – der Explorer und Netzlaufwerke werden aber schon bei einigen zehntausend Elementen sehr träge\n" +
                "Der Vorgabewert 9.999 hält Ordner auf allen Dateisystemen bedienbar. Für SharePoint empfiehlt sich 5.000.");
            limDepth = AddLimit(lims, "Max. Ordnertiefe:", numDepth, 1, 1000, 100,
                "Wie viele Ordnerebenen unterhalb des zu bearbeitenden Ordners erlaubt sind. Hintergrund:\n" +
                "• Google Drive: höchstens 100 Ebenen in „Meine Ablage“, in geteilten Ablagen nur 20 (Ankreuzen von Google Drive setzt 20)\n" +
                "• Windows, OneDrive, Dropbox: keine eigene Grenze – tiefe Strukturen stoßen aber schnell an die Pfadlänge\n" +
                "Gemeldet wird der erste Ordner jenseits der Grenze als „Zu tief verschachtelt“; alles darunter liegt ebenfalls zu tief. Behoben wird das von Hand, indem Ebenen zusammengefasst werden.");
            lblPrefix = UiUtil.Lbl("Ablageordner am Ziel:");
            string prefixHint = "Ordner am Archivziel, in dem die Daten später liegen werden, z. B. Dokumente/Archiv/. Seine Länge wird bei jeder Datei zur Pfadlänge addiert, damit die Pfade auch am Ziel nicht zu lang werden. Leer lassen, wenn die Daten direkt in die oberste Ebene kommen. Es wird dadurch nichts verschoben oder umbenannt.";
            UiUtil.Hint(tip, lblPrefix, prefixHint); UiUtil.Hint(tip, txtPrefix, prefixHint);
            txtPrefix.DropDownStyle = ComboBoxStyle.DropDown; txtPrefix.MaxDropDownItems = HistMax;
            txtPrefix.Margin = new Padding(3, 4, 3, 3);
            LoadHistory(txtPrefix, PrefixHistKey, null);
            lims.Add(new FieldGrid.Field { Label = lblPrefix, Input = txtPrefix, Wide = true });
            lims.Add(new FieldGrid.Field { Label = lblProfile, Input = cmbProfile, Extra = btnProf, Wide = true, Below = true });
            // gleich breite Spalten, auch wenn eine Beschriftung fett wird oder sich die Herkunft eines Werts ändert
            lims.LabelWidth = () => Limits().Select(l => l.Lbl).Concat(new[] { lblPrefix, lblProfile }).Max(l => TextRenderer.MeasureText(l.Text, boldFont).Width + l.Margin.Horizontal);
            lims.NoteWidth = () =>
            {
                Font f = limPath.Src.Font;
                var texts = TargetBoxes().Select(c => "← " + c.Text).Concat(new[] { L.T("Vorgabe"), L.T("manuell") });
                return texts.Max(t => TextRenderer.MeasureText(t, f).Width) + limPath.Src.Margin.Horizontal + 4;
            };
            lblLimitNote.AutoSize = true; lblLimitNote.Margin = new Padding(3, 0, 3, 4); lblLimitNote.ForeColor = Color.FromArgb(0, 70, 140); lblLimitNote.Font = italicFont;
            foreach (CheckBox c in TargetBoxes()) c.CheckedChanged += delegate { RecalcLimits(false); ScheduleReeval(); };
            txtPrefix.TextChanged += delegate { ScheduleReeval(); };
            reevalTimer.Tick += delegate
            {
                reevalTimer.Stop();
                if (busy) { reevalTimer.Start(); return; }   // nach dem laufenden Vorgang nachholen
                ReevaluateAsync();
            };
            // zugeklappt: eine Zeile mit den geltenden Kriterien, Klick klappt auf
            critSum = UiUtil.Flow();
            critSum.Padding = new Padding(3, 0, 0, 0);
            string sumHint = "Kriterien, mit denen das Audit prüft. Anklicken, um sie anzusehen oder zu ändern.";
            AddSum(lblSumTargets, sumHint);
            foreach (Limit lim in Limits()) { lim.Sum = new Label(); AddSum(lim.Sum, null); }
            foreach (Label l in new[] { lblSumPrefix, lblSumProfile, lblSumDeep }) AddSum(l, sumHint);
            UiUtil.Hint(tip, lblSumDeep, "Beim Audit wird zusätzlich jede Datei probeweise geöffnet. Ein- und ausschalten unter dem Zahnrad.");
            lnkCritEdit = new LinkLabel();
            lnkCritEdit.Text = L.T("Ändern…"); lnkCritEdit.AutoSize = true; lnkCritEdit.Margin = new Padding(12, 6, 3, 3);
            lnkCritEdit.LinkClicked += delegate { OpenCrit(false); };
            T(lnkCritEdit, "Klappt die Audit-Kriterien auf. Änderungen wirken sofort auf die angezeigte Befundliste – ohne neues Einlesen.");
            critSum.Controls.Add(lnkCritEdit);
            lblSumNote.AutoSize = true; lblSumNote.Margin = new Padding(12, 6, 3, 3); lblSumNote.ForeColor = Color.FromArgb(0, 70, 140); lblSumNote.Font = italicFont;
            critSum.Controls.Add(lblSumNote);
            // aufgeklappt: Bestätigung unter den Grenzwerten
            critBtns = UiUtil.Flow();
            btnCritOk = UiUtil.Btn("OK – Audit starten", delegate { CritOk(); });
            btnCritOk.Font = boldFont;
            T(btnCritOk, "Übernimmt die Kriterien, klappt sie zu und startet das Audit. Das Audit liest den Ordner neu ein und ändert nichts.");
            fnButtons.Add(btnCritOk);
            btnCritApply = UiUtil.Btn("Übernehmen", delegate { CloseCrit(false); });
            btnCritApply.Font = boldFont;
            T(btnCritApply, "Übernimmt die Kriterien und klappt sie zu. Eine angezeigte Befundliste ist bereits angepasst – ohne neues Einlesen.");
            var btnCritCancel = UiUtil.Btn("Abbrechen", delegate { CloseCrit(true); });
            T(btnCritCancel, "Stellt die Kriterien wieder so her, wie sie beim Aufklappen waren, und klappt sie zu.");
            lblCritNote.AutoSize = true; lblCritNote.Margin = new Padding(12, 8, 3, 3); lblCritNote.ForeColor = SystemColors.GrayText; lblCritNote.Font = italicFont;
            critBtns.Controls.Add(btnCritOk); critBtns.Controls.Add(btnCritApply); critBtns.Controls.Add(btnCritCancel);
            critBtns.Controls.Add(lblCritNote);
            critTargets = targets; critLims = lims;
            cmbProfile.TextChanged += delegate { UpdateCritSummary(); };
            txtPrefix.TextChanged += delegate { UpdateCritSummary(); };
            RecalcLimits(false);
            string critHint = "Die Kriterien des Audits: wohin die Daten später archiviert werden und welche Grenzen dort gelten. Jedes angekreuzte Ziel bringt seine Grenzen mit (Dateigröße, Pfadlänge, Ordnertiefe); bei mehreren Zielen gilt jeweils die strengste Grenze. " +
                "Neben jedem Grenzwert steht, woher er kommt (Mauszeiger darauf zeigt die Berechnung). Von Hand geänderte Werte sind gelb markiert; ↺ stellt den berechneten Wert wieder her.\n\n" +
                "Zugeklappt zeigt die Zeile nur die geltenden Werte; anklicken klappt sie auf. Die Grenzwerte gelten auch für die Funktionen unter ③.";
            T(step2, critHint);
            step2.Cursor = Cursors.Hand;
            step2.Click += delegate { if (critOpen) CloseCrit(false); else OpenCrit(false); };
            sec2 = Section(step2, critSum, targets, lims, lblLimitNote, critBtns);
            sec2.SetSide(null, btnAudit, MidColW, SideColW);
            root.Controls.Add(sec2, 0, 1);
            ShowCrit(false);

            // --- Bereich ③: Funktion wählen → passende Optionen → Prüfen/Ausführen (von links nach rechts) ---
            var fnRow = UiUtil.Flow();
            cmbFn.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbFn.DrawMode = DrawMode.OwnerDrawFixed;
            cmbFn.ItemHeight = Font.Height + 4;
            cmbFn.MaxDropDownItems = 24;
            cmbFn.Margin = new Padding(3, 4, 3, 3);
            cmbFn.DrawItem += DrawFnItem;
            fnRow.Controls.Add(cmbFn);
            AddCheck(fnRow, cbImmediate, "Umbenennen ohne Einzelprüfung sofort ausführen", false, "Aus: Vorschläge werden angezeigt und müssen einzeln oder im Paket bestätigt werden.");
            AddCheck(fnRow, cbPermanent, "Endgültig löschen (ohne Quarantäne)", false, "Aus: gelöschte Dateien werden in den Quarantäne-Ordner verschoben und lassen sich wiederherstellen. Den Quarantäne-Ordner legen Sie unter dem Zahnrad fest.");
            AddCheck(fnRow, cbZero, "Leere Dateien (0 Byte) mit löschen", false, "Löscht auch Dateien mit 0 Byte. Solche Dateien entstehen oft durch abgebrochene Kopier- oder Speichervorgänge und sind dann wertlos. Vorsicht: Manche sind Absicht, z. B. Platzhalter wie .gitkeep oder Markierungsdateien von Programmen.");
            AddCheck(fnRow, cbRefs, "Verweise in Dokumenten mit anpassen", Settings.GetBool("VerweiseAnpassen", true),
                "Nach dem Umbenennen werden Excel-Verknüpfungen zwischen Arbeitsmappen, Hyperlinks in Word-, Excel- und PowerPoint-Dateien (.xlsx, .docx, .pptx usw.) sowie Verknüpfungen (.lnk, .url) im Ordner, die auf umbenannte Dateien oder Ordner zeigten, auf die neuen Namen umgestellt.\n" +
                "Jedes geänderte Dokument wird vorher unverändert in den Quarantäne-Ordner gesichert; „Rückgängig…“ holt es zurück.\n" +
                "Nicht erfasst: alte Formate (.xls, .doc), kennwortgeschützte Dateien und Verweise von außerhalb des Ordners.");
            cbRefs.CheckedChanged += delegate { if (!Settings.ReadOnly) { Settings.Set("VerweiseAnpassen", cbRefs.Checked); Settings.Save(); } UpdateFnOptions(); };
            AddCheck(fnRow, cbAi, "Mit KI kürzen (Claude)", Settings.GetBool("KIKuerzen", false),
                "An: Namen, die sich mit Abkürzungsliste, Datumsangaben und Füllwörtern nicht ausreichend kürzen lassen, werden nicht einfach abgeschnitten, sondern von Claude (Anthropic) sinnerhaltend gekürzt.\n" +
                "Ob das Programm vor dem Senden nachfragt, ist unter dem Zahnrad einstellbar (ab Werk: ja). Gesendet werden nur diese Namen, der Name des jeweiligen Ordners und die eingeschalteten Abkürzungen – keine Dateiinhalte, keine vollständigen Pfade. Jeder Vorschlag wird vom Programm geprüft und steht in der Vorschau in der Spalte „Herkunft“ als „KI“.\n" +
                "Voraussetzung: ein API-Schlüssel von Anthropic (Zahnrad). Die Abrechnung erfolgt über dieses Konto.");
            cbAi.CheckedChanged += delegate { if (!Settings.ReadOnly) { Settings.Set("KIKuerzen", cbAi.Checked); Settings.Save(); } };
            lnkAbbr.Text = L.T("Abkürzungen…"); lnkAbbr.AutoSize = true; lnkAbbr.Margin = new Padding(6, 7, 3, 3);
            lnkAbbr.LinkClicked += delegate { using (var f = new AbbrForm((int)numName.Value)) f.ShowDialog(this); };
            T(lnkAbbr, "Öffnet die Abkürzungsliste – auch die Wörter, die beim Kürzen wegfallen dürfen. Änderungen gelten beim nächsten Erzeugen der Vorschläge.");
            fnRow.Controls.Add(lnkAbbr);
            cbImmediate.CheckedChanged += delegate { UpdateFnOptions(); };
            cbPermanent.CheckedChanged += delegate { UpdateFnOptions(); };
            AddCheck(fnRow, cbOnline, "Auch nur online gespeicherte Dateien lesen", false,
                "Aus: Dateien, die nur in der Cloud liegen (OneDrive-Platzhalter, Symbol Wolke), werden übersprungen und als „nicht geprüft“ gemeldet.\n" +
                "An: Sie werden gelesen – dabei lädt Windows jede dieser Dateien herunter. Das kann sehr lange dauern und viel Speicherplatz belegen.");
            btnRun = UiUtil.Btn("Ausführen…", delegate { RunSelected(); });
            btnRun.Font = boldFont;
            btnRun.Margin = new Padding(12, 3, 3, 3);
            fnRow.Controls.Add(btnRun); fnButtons.Add(btnRun);
            lblBadge.AutoSize = true; lblBadge.Margin = new Padding(6, 8, 3, 3); lblBadge.Font = boldFont;
            fnRow.Controls.Add(lblBadge);
            lblFnDesc.AutoSize = true; lblFnDesc.Margin = new Padding(6, 0, 3, 4); lblFnDesc.ForeColor = Color.FromArgb(60, 60, 60);
            sec3 = Section(step3, fnRow, lblFnDesc);
            DefineFns();
            cmbFn.SelectedIndexChanged += OnFnSelected;
            BuildFnList();
            T(step3, "Probleme aus dem Audit beheben oder weitere Prüfungen starten: erst die Funktion wählen, dann die dazu passenden Optionen setzen und starten. Die Optionen erscheinen nur, wenn sie für die gewählte Funktion gelten; den Quarantäne-Ordner legen Sie unter dem Zahnrad fest. Weitere, seltener gebrauchte Funktionen öffnet „Weitere Funktionen anzeigen…“ in der Auswahl.");
            root.Controls.Add(sec3, 0, 2);

            // --- Zusammenfassung und Schnellaktion für die links gewählten Befunde ---
            var sumRow = new TableLayoutPanel();
            sumRow.ColumnCount = 2; sumRow.RowCount = 1; sumRow.AutoSize = true; sumRow.Dock = DockStyle.Fill; sumRow.Margin = new Padding(0);
            sumRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); sumRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            sumRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lblSummary.AutoSize = true; lblSummary.Anchor = AnchorStyles.Left; lblSummary.Margin = new Padding(3, 4, 3, 6);
            lblSummary.Font = boldFont;
            T(lblSummary, "Ergebnis des letzten Laufs: wie viele Dateien und Ordner geprüft und wie viele Befunde gefunden wurden.");
            lblSummary.Text = L.T("Ordner eingeben, einfügen, hierher ziehen oder über „Ordner wählen…“ auswählen – dann „Einlesen & Auditieren“ drücken.");
            btnQuick = UiUtil.Btn("", delegate { RunQuick(); });
            btnQuick.Visible = false; btnQuick.Anchor = AnchorStyles.Left; btnQuick.Margin = new Padding(12, 0, 3, 3);
            T(btnQuick, "Führt die passende Aktion für die links gewählten Befunde aus – mit Vorschau bzw. Rückfrage, genau wie über die rechte Maustaste in der Liste.");
            sumRow.Controls.Add(lblSummary, 0, 0); sumRow.Controls.Add(btnQuick, 1, 0);
            root.Controls.Add(sumRow, 0, 3);

            // --- Zeile 5: Übersicht + Details ---
            var split = new SplitContainer();
            split.Dock = DockStyle.Fill; split.FixedPanel = FixedPanel.Panel1;
            gridSum = UiUtil.Grid(false);
            gridSum.ReadOnly = true; gridSum.MultiSelect = false;
            gridSum.Columns.Add(UiUtil.Col("Kategorie", 125, true));
            gridSum.Columns.Add(UiUtil.Col("Problem / Aktion", 215, true));
            gridSum.Columns.Add(UiUtil.Col("Anzahl", 65, true));
            gridSum.Columns.Add(UiUtil.Col("Größe", 75, true));
            gridSum.Columns[2].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            gridSum.Columns[3].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            foreach (DataGridViewColumn c in gridSum.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            gridSum.SelectionChanged += delegate
            {
                if (sumLoading || gridSum.SelectedRows.Count == 0) return;
                var t = gridSum.SelectedRows[0].Tag as string[];
                if (t != null) { view.SetFilter(t[0], t[1]); UpdateQuick(t[0], t[1]); }
            };
            split.Panel1.Controls.Add(gridSum);
            view.Dock = DockStyle.Fill;
            view.DeleteRequested += DeleteSelected;
            view.RepairRequested += RepairSelected;
            view.ShortenRequested += ShortenSelected;
            split.Panel2.Controls.Add(view);
            // Startzustand: kurze Anleitung, bis die erste Liste erscheint
            // statt die Liste zu überdecken: Liste ausblenden, bis die erste Befundliste erscheint
            lblStart.Dock = DockStyle.Fill; lblStart.TextAlign = ContentAlignment.MiddleCenter;
            view.Visible = false;
            lblStart.BackColor = SystemColors.Window; lblStart.ForeColor = Color.FromArgb(70, 85, 105);
            lblStart.Font = new Font("Segoe UI", 11f);
            lblStart.Text = L.T("So geht's:") + "\r\n\r\n" +
                L.T("① Archivdaten wählen – eintippen, aus dem Explorer hierher ziehen oder „Ordner wählen…“") + "\r\n" +
                L.T("② „Einlesen & Auditieren“ drücken, die Audit-Kriterien prüfen und mit „OK – Audit starten“ bestätigen") + "\r\n" +
                L.T("③ Gefundene Probleme mit einer Funktion beheben – oder mit der rechten Maustaste in der Liste") + "\r\n\r\n" +
                L.T("Das Audit ändert nichts. Änderungen gibt es nur über ③, und auch dort erst nach Rückfrage.");
            split.Panel2.Controls.Add(lblStart);
            lblStart.BringToFront();
            root.Controls.Add(split, 0, 4);

            // --- Zeile 6: Status ---
            var status = new TableLayoutPanel();
            status.Dock = DockStyle.Fill; status.AutoSize = true; status.ColumnCount = 3; status.Margin = new Padding(0, 4, 0, 0);
            status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            status.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            status.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            lblStatus.Dock = DockStyle.Fill; lblStatus.AutoEllipsis = true; lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.LinkBehavior = LinkBehavior.HoverUnderline;
            lblStatus.Links.Clear();
            lblStatus.TextChanged += delegate { KeepStatusLink(); };
            lblStatus.LinkClicked += delegate (object s, LinkLabelLinkClickedEventArgs e) { if (e.Button == MouseButtons.Left) OpenStatusFile(false); };
            var statusMenu = new ContextMenuStrip();
            statusMenu.Items.Add(L.T("Öffnen"), null, delegate { OpenStatusFile(false); });
            statusMenu.Items.Add(L.T("Im Ordner anzeigen"), null, delegate { OpenStatusFile(true); });
            statusMenu.Items.Add(L.T("Pfad kopieren"), null, delegate { try { Clipboard.SetText(statusFile); } catch (Exception) { } });
            statusMenu.Opening += delegate (object s, System.ComponentModel.CancelEventArgs e) { e.Cancel = lblStatus.Links.Count == 0 || statusFile == null; };
            lblStatus.ContextMenuStrip = statusMenu;
            lblStatus.Text = L.T("Bereit");
            bar.Style = ProgressBarStyle.Marquee; bar.Width = 140; bar.Visible = false; bar.Margin = new Padding(3, 6, 3, 3); bar.Height = 16;
            btnCancel = UiUtil.Btn("Abbrechen", delegate { CancelClicked(); });
            btnCancel.Enabled = false;
            T(btnCancel, "Bricht den laufenden Vorgang ab. Bereits ausgeführte Änderungen bleiben bestehen und stehen in der CSV-Datei.");
            T(lblStatus, StatusHint);
            gridSum.Columns[0].ToolTipText = L.T("Art des Befunds");
            gridSum.Columns[1].ToolTipText = L.T("Genaues Problem. Zeile anklicken, um rechts nur diese Befunde zu sehen.");
            gridSum.Columns[2].ToolTipText = L.T("Anzahl der betroffenen Dateien und Ordner");
            gridSum.Columns[3].ToolTipText = L.T("Gesamtgröße der betroffenen Dateien");
            status.Controls.Add(lblStatus, 0, 0); status.Controls.Add(bar, 1, 0); status.Controls.Add(btnCancel, 2, 0);
            outer.Controls.Add(status, 0, 2);

            // --- Umschaltung und Bereich „Sichern“ (liest seine Daten erst, wenn er gezeigt wird) ---
            viewSwitch = new ViewSwitch(tip);
            viewSwitch.Switched += delegate (bool backup) { ShowView(backup, true); };
            backupView = new BackupView(backupQueue) { Visible = false };
            backupView.CheckBusy = () => busy;
            backupView.Status += delegate (string text)
            {
                backupResult = text;
                if (!busy && !backupShown) lblStatus.Text = text;
            };
            // Ereignis aus dem Hintergrund-Thread der Warteschlange: auf den Oberflächen-Thread wechseln
            backupQueue.Changed += delegate
            {
                try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)UpdateBackupStatus); }
                catch (InvalidOperationException) { }
            };
            checkPanel = root;
            var host = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
            host.Controls.Add(root);
            host.Controls.Add(backupView);
            mainPanel = host;
            outer.Controls.Add(viewSwitch, 0, 0);
            outer.Controls.Add(host, 0, 1);
            // Tab-Reihenfolge wie bisher: erst die Bereiche, dann die Statuszeile, die Umschaltung zuletzt
            host.TabIndex = 0; status.TabIndex = 1; viewSwitch.TabIndex = 2;

            Controls.Add(outer);
            Shown += delegate
            {
                split.SplitterDistance = Math.Min(500, Math.Max(200, split.Width / 3));
                // gemerkte Ansicht; Bildschirmfotos beginnen immer mit „Prüfen“ (die Modi „sichern…“ schalten selbst um)
                if (ShotFile == null && Settings.Get(@"Ansicht", @"pruefen") == @"sichern") ShowView(true, false);
                if (AutoPath != null && ShotDialog == "cached")
                {
                    // Testmodus: nur den Ordner eintragen und zeigen, was aus dem Speicher kommt
                    ShotDialog = null;
                    txtPath.Text = AutoPath;
                    var t = new System.Windows.Forms.Timer();
                    t.Interval = 3000;
                    t.Tick += delegate { t.Stop(); SaveShot(this, ShotFile); Close(); };
                    t.Start();
                }
                else if (AutoPath != null) { if (ShotDialog == "cachesave") ShotDialog = null; txtPath.Text = AutoPath; Start(Fn.Toxic); }
                else if (!Settings.ReadOnly && txtPath.Text.Length == 0) txtPath.Text = Settings.Get("LetzterOrdner", "");
            };

            // zuletzt geladenes Grenzwert-Profil wiederherstellen
            string lastProfile = Settings.Get("LetztesProfil", "");
            if (lastProfile.Length > 0 && Settings.Get("Profil." + lastProfile, "").Length > 0) { LoadProfile(lastProfile); lblStatus.Text = L.T("Bereit") + " · " + L.F("Profil „{0}“ geladen.", lastProfile); }

            valTimer.Interval = 600;
            valTimer.Tick += delegate { valTimer.Stop(); ValidateAsync(); };
            uiTimer.Interval = 150;
            uiTimer.Tick += delegate { if (busy) lblStatus.Text = progress.Text; else if (backupShown) lblStatus.Text = BackupProgressText(); };
        }

        // ---------- Einstellungen und Quarantäne-Ordner ----------
        /// <summary>true, wenn das Fenster nach dem Schließen neu aufgebaut werden soll (Sprache geändert).</summary>
        public bool RestartRequested;

        static List<string> ReadHistory(string key)
        {
            return Settings.Get(key, "").Split('|').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        }

        /// <summary>Füllt die Liste eines Pfadfelds mit den zuletzt verwendeten Pfaden (neueste zuerst); der Feldinhalt bleibt.</summary>
        internal static void LoadHistory(ComboBox box, string key, string current)
        {
            var list = ReadHistory(key);
            if (!string.IsNullOrEmpty(current) && !list.Any(s => string.Equals(s, current, StringComparison.OrdinalIgnoreCase))) list.Insert(0, current);
            string text = box.Text;
            box.BeginUpdate();
            box.Items.Clear();
            foreach (string s in list.Take(HistMax)) box.Items.Add(s);
            box.EndUpdate();
            box.Text = text;
        }

        /// <summary>Setzt einen Pfad an die Spitze des Verlaufs (höchstens zehn Einträge, keine Doppelten) und speichert.</summary>
        static void AddHistory(ComboBox box, string key, string v)
        {
            PushHistory(key, v);
            Settings.Save();
            LoadHistory(box, key, null);
        }

        /// <summary>Setzt einen Pfad an die Spitze des Verlaufs, ohne zu speichern.</summary>
        internal static void PushHistory(string key, string v)
        {
            v = (v ?? "").Trim();
            if (Settings.ReadOnly || v.Length == 0 || v.IndexOf('|') >= 0) return;
            var list = ReadHistory(key).Where(s => !string.Equals(s, v, StringComparison.OrdinalIgnoreCase)).ToList();
            list.Insert(0, v);
            Settings.Set(key, string.Join("|", list.Take(HistMax).ToArray()));
        }

        /// <summary>Quarantäne-Ordner laut Einstellung (Zahnrad) als vollständiger Pfad; relative Angaben gelten ab dem Programmordner. null = ungültig.</summary>
        string QuarDir()
        {
            return Settings.ResolveDir(Settings.Get("Quarantaene", Path.Combine(exeDir, "Quarantäne")), exeDir, "Quarantäne");
        }

        /// <summary>Zielordner eines Laufs: der Quarantäne-Ordner selbst oder – je nach Einstellung – ein Unterordner mit Datum und Uhrzeit.</summary>
        static string QuarTarget(string q)
        {
            if (q == null || !Settings.GetBool("QuarantaeneJeLauf", false)) return q;
            return Path.Combine(q, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
        }

        /// <summary>Hinweistext, falls die Quarantäne auf einem anderen Laufwerk liegt als die Daten (dann wird kopiert statt verschoben).</summary>
        static string OtherDriveHint(string root, string q)
        {
            if (q == null || root == null || !Settings.GetBool("QuarantaeneHinweis", true)) return "";
            if (string.Equals(Native.VolumeRoot(root), Native.VolumeRoot(q), StringComparison.OrdinalIgnoreCase)) return "";
            return "\r\n\r\n" + L.T("Hinweis: Der Quarantäne-Ordner liegt auf einem anderen Laufwerk als die Daten. Jede Datei wird kopiert, per Prüfsumme verglichen und erst dann am Ursprung gelöscht – das dauert länger und braucht dort Speicherplatz.");
        }

        /// <summary>Ordner für die Ergebnisdateien (CSV): laut Einstellung, sonst der Programmordner.</summary>
        string CsvDir()
        {
            string s = Settings.Get("Ergebnisordner", "");
            if (s.Length == 0) return exeDir;
            string d = Settings.ResolveDir(s, exeDir, "");
            if (d == null) return exeDir;
            try { Directory.CreateDirectory(d); } catch (Exception) { return exeDir; }
            return d;
        }

        /// <summary>Öffnet das Zahnradfenster; focusQuar: gleich im Feld für den Quarantäne-Ordner.</summary>
        void OpenSettings(bool focusQuar = false)
        {
            if (busy || BackupBlocks()) return;   // ein Sprachwechsel baut das Fenster neu auf
            using (var f = new SettingsForm(exeDir) { FocusQuar = focusQuar })
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                RecalcLimits(false);
                BuildFnList();
                Engine.CleanupQuarantine = Settings.GetBool("QuarantaeneAufraeumen", true);
                UpdateCritSummary();
                if (critOpen) OpenCrit(critAudit);   // Hinweis zur Zugriffsprüfung auffrischen
                // nur ein anderer Quarantäne-Ordner verlangt neues Einlesen (er wird beim Einlesen übersprungen); Grenzwerte werden neu bewertet
                if (scanOpt == null || !string.Equals(QuarDir(), scanOpt.Exclude, StringComparison.OrdinalIgnoreCase)) { scanStale = true; scanCached = false; }
                if (f.LanguageChanged) { RestartRequested = true; Close(); }
            }
        }

        /// <summary>Prüft den Quarantäne-Ordner vor einer Aktion. Bei endgültigem Löschen wird er nicht gebraucht.</summary>
        bool GetQuar(string root, bool needed, out string q)
        {
            q = QuarDir();
            if (!needed) return true;
            string problem = null;
            if (q == null) problem = L.T("Der Quarantäne-Ordner ist nicht korrekt angegeben.");
            else if (string.Equals(q, root, StringComparison.OrdinalIgnoreCase)) problem = L.T("Der Quarantäne-Ordner darf nicht der zu bearbeitende Ordner selbst sein.");
            else if (File.Exists(q)) problem = L.T("Unter dem Namen des Quarantäne-Ordners existiert bereits eine Datei.");
            if (problem == null) return true;
            if (UiUtil.Box(this, problem + "\r\n\r\n" + L.T("Den Quarantäne-Ordner legen Sie unter dem Zahnrad (Einstellungen) fest. Einstellungen jetzt öffnen?"),
                "Quarantäne-Ordner", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                BeginInvoke((Action)delegate { OpenSettings(true); });   // erst nach dem Abbruch der Aktion
            return false;
        }

        // ---------- Aufbau-Helfer ----------
        void AddCheck(Control f, CheckBox c, string text, bool on, string hint)
        {
            c.Text = L.T(text); c.AutoSize = true; c.Checked = on; c.Margin = new Padding(6, 6, 3, 3);
            UiUtil.Hint(tip, c, hint);
            f.Controls.Add(c);
        }

        Label StepLabel(string text)
        {
            var l = new Label();
            l.Text = L.T(text); l.AutoSize = true;
            l.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            l.ForeColor = Color.FromArgb(0, 70, 140);
            l.Margin = new Padding(2, 6, 6, 2);
            return l;
        }

        /// <summary>
        /// Ein Bereich des Fensters: Schrittbeschriftung links, Zeilen rechts untereinander, leicht getönter Hintergrund.
        /// Die Höhe wird selbst berechnet – verschachtelte, sich selbst bemessende Tabellen messen umbrechende Zeilen falsch.
        /// </summary>
        sealed class SectionPanel : Panel
        {
            readonly Label step;
            readonly Control[] rows;
            readonly HashSet<Control> hidden = new HashSet<Control>();
            /// <summary>Rechte Spalten (Bereiche ① und ②): Mid = Statuszeichen, Side = Knopf. Die Zeilen enden davor, bündig mit dem Pfadfeld.</summary>
            Control mid, side;
            Func<int> midW, sideW;

            public void SetSide(Control mid, Control side, Func<int> midW, Func<int> sideW)
            {
                this.mid = mid; this.side = side; this.midW = midW; this.sideW = sideW;
                foreach (Control c in new[] { mid, side }) if (c != null) { c.Dock = DockStyle.None; c.Anchor = AnchorStyles.None; Controls.Add(c); }
            }

            int Reserve { get { return (midW != null ? midW() : 0) + (sideW != null ? sideW() : 0); } }

            int SideHeight
            {
                get
                {
                    int h = 0;
                    if (side != null) h = Math.Max(h, side.GetPreferredSize(Size.Empty).Height + side.Margin.Vertical);
                    if (mid != null) h = Math.Max(h, mid.Height + mid.Margin.Vertical);
                    return h;
                }
            }

            public SectionPanel(Label step, Control[] rows)
            {
                this.step = step; this.rows = rows;
                BackColor = Color.FromArgb(238, 243, 249); Margin = new Padding(0, 0, 0, 6); Padding = new Padding(4, 3, 4, 3);
                Dock = DockStyle.Fill; AutoSize = true;
                Controls.Add(step);
                foreach (Control r in rows) { r.AutoSize = false; r.Dock = DockStyle.None; Controls.Add(r); }
            }

            /// <summary>Zeile ein- oder ausblenden (unabhängig davon, ob das Fenster schon sichtbar ist).</summary>
            public void Show(Control row, bool on)
            {
                if (on) hidden.Remove(row); else hidden.Add(row);
                row.Visible = on;
                if (Parent != null) Parent.PerformLayout(); else PerformLayout();
            }

            int StepWidth { get { return step.MinimumSize.Width > 0 ? step.MinimumSize.Width : step.PreferredWidth; } }

            int ContentWidth(int total) { return Math.Max(80, total - Padding.Horizontal - StepWidth - Reserve); }

            public override Size GetPreferredSize(Size proposed)
            {
                int w = proposed.Width > 0 && proposed.Width < 100000 ? proposed.Width : Width;
                int cw = ContentWidth(w), h = 0;
                foreach (Control r in rows)
                    if (!hidden.Contains(r)) h += r.GetPreferredSize(new Size(cw - r.Margin.Horizontal, 0)).Height + r.Margin.Vertical;
                h = Math.Max(h, SideHeight);
                return new Size(w, Math.Max(h, step.PreferredHeight + step.Margin.Vertical) + Padding.Vertical);
            }

            protected override void OnLayout(LayoutEventArgs e)
            {
                int cw = ContentWidth(ClientSize.Width), x = Padding.Left + StepWidth, y = Padding.Top;
                step.SetBounds(Padding.Left + step.Margin.Left, Padding.Top + step.Margin.Top, StepWidth - step.Margin.Left, step.PreferredHeight);
                foreach (Control r in rows)
                {
                    if (hidden.Contains(r)) continue;
                    int h = r.GetPreferredSize(new Size(cw - r.Margin.Horizontal, 0)).Height;
                    r.SetBounds(x + r.Margin.Left, y + r.Margin.Top, cw - r.Margin.Horizontal, h);
                    y += h + r.Margin.Vertical;
                }
                int mw = midW != null ? midW() : 0, sw = sideW != null ? sideW() : 0;
                if (mid != null) mid.SetBounds(x + cw + mid.Margin.Left, Padding.Top + mid.Margin.Top, mw - mid.Margin.Horizontal, mid.Height);
                if (side != null) side.SetBounds(x + cw + mw + side.Margin.Left, Padding.Top + side.Margin.Top, sw - side.Margin.Horizontal, side.GetPreferredSize(Size.Empty).Height);
            }
        }

        SectionPanel sec3;

        static SectionPanel Section(Label step, params Control[] rows) { return new SectionPanel(step, rows); }

        /// <summary>Breite der Spalte mit dem Statuszeichen hinter dem Pfadfeld.</summary>
        int MidColW() { return lblState.Width + lblState.Margin.Horizontal; }

        /// <summary>Breite der Knopfspalte: der breitere von „Ordner wählen…“ und „Einlesen &amp; Auditieren“.</summary>
        int SideColW()
        {
            int w = 0;
            foreach (Button b in new[] { btnChoose, btnAudit }) if (b != null) w = Math.Max(w, b.GetPreferredSize(Size.Empty).Width + b.Margin.Horizontal);
            return w;
        }

        // ---------- Bereich ② Audit-Kriterien: auf- und zuklappen ----------
        readonly Dictionary<Label, Label> sumSep = new Dictionary<Label, Label>();

        /// <summary>Fügt der Zusammenfassung einen Eintrag hinzu, ab dem zweiten mit einem Trennpunkt davor.</summary>
        void AddSum(Label l, string hint)
        {
            if (critSum.Controls.Count > 0)
            {
                var sep = new Label();
                sep.Text = "·"; sep.AutoSize = true; sep.Margin = new Padding(5, 6, 5, 3); sep.ForeColor = SystemColors.GrayText; sep.Cursor = Cursors.Hand;
                sep.Click += delegate { OpenCrit(false); };
                critSum.Controls.Add(sep);
                sumSep[l] = sep;
            }
            l.AutoSize = true; l.Margin = new Padding(0, 6, 0, 3); l.Cursor = Cursors.Hand;
            l.Click += delegate { OpenCrit(false); };
            if (hint != null) UiUtil.Hint(tip, l, hint);
            critSum.Controls.Add(l);
        }

        void SumVisible(Label l, bool on)
        {
            l.Visible = on;
            Label sep;
            if (sumSep.TryGetValue(l, out sep)) sep.Visible = on;
        }

        void ShowCrit(bool open)
        {
            if (sec2 == null) return;
            sec2.Show(critSum, !open); sec2.Show(critTargets, open); sec2.Show(critLims, open); sec2.Show(critBtns, open);
            sec2.Show(lblLimitNote, open && lblLimitNote.Text.Length > 0);
        }

        /// <summary>„Audit“: Kriterien aufklappen; gestartet wird erst mit „OK – Audit starten“.</summary>
        void OnAuditClick()
        {
            if (busy || BackupBlocks()) return;
            if (critOpen && critAudit) { btnCritOk.Focus(); return; }
            OpenCrit(true);
        }

        /// <summary>Klappt die Kriterien auf. audit = über „Audit“ geöffnet: OK startet das Audit, sonst „Übernehmen“.</summary>
        void OpenCrit(bool audit)
        {
            if (!critOpen) { critSnapshot = CritState(); critSnapshotProfile = cmbProfile.Text; }
            critOpen = true; critAudit = audit;
            btnCritOk.Visible = audit; btnCritApply.Visible = !audit;
            lblCritNote.Text = audit
                ? L.T("Das Audit liest den Ordner neu ein und ändert nichts.") + " " + (DeepOn() ? L.T("Zugriffsprüfung jeder Datei: an (Zahnrad).") : L.T("Zugriffsprüfung jeder Datei: aus (Zahnrad)."))
                : L.T("Änderungen wirken sofort auf die angezeigte Befundliste – ohne neues Einlesen. „Abbrechen“ stellt den vorherigen Stand wieder her.");
            ShowCrit(true);
            if (audit) { if (btnCritOk.Enabled) btnCritOk.Focus(); }
            else btnCritApply.Focus();
        }

        /// <summary>Klappt die Kriterien zu; revert = „Abbrechen“: Stand vom Aufklappen wiederherstellen.</summary>
        void CloseCrit(bool revert)
        {
            if (!critOpen) return;
            if (revert && critSnapshot != null)
            {
                if (critSnapshot != CritState()) ApplyCrit(critSnapshot);
                cmbProfile.Text = critSnapshotProfile;
            }
            critOpen = false; critAudit = false; critSnapshot = null;
            if (!revert && !Settings.ReadOnly && txtPrefix.Text.Trim().Length > 0) AddHistory(txtPrefix, PrefixHistKey, txtPrefix.Text);
            ShowCrit(false);
            UpdateCritSummary();
        }

        /// <summary>Hinweis über dem Vorschlagsfenster: zuerst KI-Vorschläge und abgeschnittene Namen, dann die Bedienung. extra = deutscher Zusatztext.</summary>
        /// <summary>Hinweis, dass Namen ohne Rückfrage an Claude gesendet wurden (Einstellung unter dem Zahnrad).</summary>
        internal static string SentNote(int n)
        {
            return L.F("{0} Namen an Claude gesendet (ohne Rückfrage, einstellbar unter dem Zahnrad).", n.ToString("N0"));
        }

        /// <param name="note">optional: zusätzlicher Hinweis ganz vorn (z. B. ohne Rückfrage an Claude gesendet)</param>
        internal static string RenameHint(List<Proposal> props, string extra, string note)
        {
            string hint = RenameHint(props, extra);
            return string.IsNullOrEmpty(note) ? hint : note + " " + hint;
        }

        internal static string RenameHint(List<Proposal> props, string extra)
        {
            string hint = L.T("Markierte Vorschläge werden ausgeführt. Den neuen Namen können Sie direkt in der gelben Spalte ändern.") + " " + L.T(extra);
            int fromAi = props.Count(x => x.Origin == Origin.Ai), cut = props.Count(x => x.Origin == Origin.Cut);
            if (cut == 1) hint = L.T("1 Name ließ sich mit den Regeln nicht weit genug kürzen und wurde am Ende abgeschnitten (Spalte „Herkunft“: „Abgeschnitten“) – bitte prüfen.") + " " + hint;
            else if (cut > 1) hint = L.F("{0} Namen ließen sich mit den Regeln nicht weit genug kürzen und wurden am Ende abgeschnitten (Spalte „Herkunft“: „Abgeschnitten“) – bitte prüfen.", cut.ToString("N0")) + " " + hint;
            if (fromAi == 1) hint = L.T("1 Vorschlag stammt von Claude (Spalte „Herkunft“: „KI“) – bitte besonders genau prüfen.") + " " + hint;
            else if (fromAi > 1) hint = L.F("{0} Vorschläge stammen von Claude (Spalte „Herkunft“: „KI“) – bitte besonders genau prüfen.", fromAi.ToString("N0")) + " " + hint;
            return hint;
        }

        void CritOk()
        {
            if (busy || BackupBlocks() || !EnsurePath(false)) return;
            CloseCrit(false);
            Start(Fn.Toxic);
        }

        /// <summary>Zugriffsprüfung beim Audit (Einstellung im Zahnradfenster).</summary>
        static bool DeepOn() { return Settings.GetBool("Zugriffspruefung", false); }

        /// <summary>Zusammenfassung im zugeklappten Bereich ②: Archivziele, Grenzwerte, Ablageordner, Profil.</summary>
        void UpdateCritSummary()
        {
            if (critSum == null || limPath == null || limPath.Sum == null) return;
            string[] on = TargetBoxes().Where(c => c.Checked).Select(c => c.Text).ToArray();
            lblSumTargets.Text = on.Length == 0 ? L.T("Kein Archivziel angekreuzt") : L.F("Archivziel: {0}", string.Join(", ", on));
            SumLimit(limPath, L.F("Pfad {0}", numPath.Value.ToString("N0")));
            SumLimit(limName, L.F("Name {0}", numName.Value.ToString("N0")));
            SumLimit(limSize, L.F("Datei {0} GB", numSize.Value.ToString("N0")));
            SumLimit(limItems, L.F("{0} je Ordner", numItems.Value.ToString("N0")));
            SumLimit(limDepth, L.F("Tiefe {0}", numDepth.Value.ToString("N0")));
            string prefix = txtPrefix.Text.Trim(), prof = cmbProfile.Text.Trim();
            lblSumPrefix.Text = L.F("Ablageordner: {0}", prefix); SumVisible(lblSumPrefix, prefix.Length > 0);
            lblSumProfile.Text = L.F("Profil: {0}", prof); SumVisible(lblSumProfile, prof.Length > 0);
            lblSumDeep.Text = L.T("mit Zugriffsprüfung"); SumVisible(lblSumDeep, DeepOn());
            if (!critOpen && sec2 != null && sec2.Parent != null) sec2.Parent.PerformLayout();
        }

        void SumLimit(Limit lim, string text)
        {
            lim.Sum.Text = text;
            lim.Sum.BackColor = lim.Manual ? Color.FromArgb(255, 238, 170) : Color.Transparent;
            UiUtil.Hint(tip, lim.Sum, lim.Lbl.Text + " " + lim.Num.Value.ToString("N0") + "  " + (lim.Manual ? L.T("manuell") : lim.Source) + "\n\n" + lim.Why + "\n\n" +
                L.T("Anklicken, um die Kriterien anzusehen oder zu ändern."));
        }

        // ---------- Statuszeile mit anklickbarer Ergebnisdatei ----------
        const string StatusHint = "Zeigt, was das Programm gerade tut. Nach einem Lauf steht hier der Name der Ergebnisdatei: Anklicken öffnet sie, die rechte Maustaste bietet „Im Ordner anzeigen“ und „Pfad kopieren“.";

        /// <summary>Setzt die Statuszeile; der Dateiname von file (er muss in text vorkommen) wird anklickbar.</summary>
        void SetStatusFile(string text, string file)
        {
            statusFile = file; statusLinkName = Path.GetFileName(file);
            statusLinkStart = text.LastIndexOf(statusLinkName, StringComparison.Ordinal);
            lblStatus.Text = text;
            KeepStatusLink();
            UiUtil.Hint(tip, lblStatus, L.T(StatusHint) + "\n\n" + file);
        }

        /// <summary>Nach jeder Textänderung: Link nur behalten, solange der Dateiname noch an derselben Stelle steht (z. B. bei angehängtem Text).</summary>
        void KeepStatusLink()
        {
            if (settingStatus) return;
            settingStatus = true;
            try
            {
                lblStatus.Links.Clear();
                string t = lblStatus.Text;
                if (statusFile != null && statusLinkStart >= 0 && statusLinkStart + statusLinkName.Length <= t.Length &&
                    string.CompareOrdinal(t, statusLinkStart, statusLinkName, 0, statusLinkName.Length) == 0)
                    lblStatus.Links.Add(statusLinkStart, statusLinkName.Length, statusFile);
            }
            finally { settingStatus = false; }
        }

        /// <summary>Öffnet die Datei aus der Statuszeile; ohne passendes Programm (oder auf Wunsch) im Explorer markiert.</summary>
        void OpenStatusFile(bool inFolder)
        {
            string f = statusFile;
            if (f == null) return;
            if (!File.Exists(f))
            {
                UiUtil.Box(this, L.F("Die Datei gibt es nicht mehr:\r\n{0}", f), "Ergebnisdatei", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!inFolder)
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f) { UseShellExecute = true }); return; }
                catch (Exception) { }   // kein Programm für diesen Dateityp: im Explorer zeigen
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + f + "\""); } catch (Exception) { }
        }

        // ---------- Grenzwerte: Herkunft anzeigen, Handänderungen markieren ----------
        sealed class Limit
        {
            public NumericUpDown Num;
            /// <summary>Sum: der Wert in der Zusammenfassung des zugeklappten Bereichs ②.</summary>
            public Label Lbl, Src, Sum;
            public Button Reset;
            /// <summary>Manual: von Hand abweichend vom berechneten Wert. Setting: das Programm setzt gerade den Wert.</summary>
            public bool Manual, Setting;
            public decimal Auto;
            public string Source = "", Why = "";
        }

        Limit limPath, limName, limSize, limItems, limDepth;
        Limit[] Limits() { return new[] { limPath, limName, limSize, limItems, limDepth }; }

        Limit AddLimit(FieldGrid f, string label, NumericUpDown n, int min, int max, int val, string hint)
        {
            n.Minimum = min; n.Maximum = max; n.Value = val; n.Width = 80; n.ThousandsSeparator = true; n.Margin = new Padding(3, 4, 3, 3);
            var lim = new Limit();
            lim.Num = n; lim.Auto = val;
            lim.Lbl = UiUtil.Lbl(label);
            lim.Src = new Label();
            lim.Src.AutoSize = true; lim.Src.Margin = new Padding(3, 8, 0, 3); lim.Src.ForeColor = SystemColors.GrayText; lim.Src.Cursor = Cursors.Help;
            lim.Src.Font = new Font(Font.FontFamily, 8.25f);
            lim.Reset = UiUtil.Btn("↺", delegate { lim.Manual = false; SetLimit(lim, lim.Auto); ShowSrc(lim); });
            lim.Reset.Visible = false; lim.Reset.Margin = new Padding(2, 3, 0, 3); lim.Reset.Padding = new Padding(1, 0, 1, 0);
            T(lim.Reset, "Setzt den Wert auf den zurück, der sich aus den angekreuzten Archivzielen ergibt.");
            UiUtil.Hint(tip, lim.Lbl, hint); UiUtil.Hint(tip, n, hint);
            n.ValueChanged += delegate { ScheduleReeval(); };
            n.ValueChanged += delegate
            {
                if (lim.Setting || applyingProfile) return;
                lim.Manual = n.Value != lim.Auto;
                ShowSrc(lim);
            };
            n.ValueChanged += delegate { UpdateCritSummary(); };
            f.Add(new FieldGrid.Field { Label = lim.Lbl, Input = n, Note = lim.Src, Extra = lim.Reset });
            return lim;
        }

        static void SetLimit(Limit lim, decimal v)
        {
            lim.Setting = true;
            try { lim.Num.Value = Math.Max(lim.Num.Minimum, Math.Min(lim.Num.Maximum, v)); }
            finally { lim.Setting = false; }
        }

        void ShowSrc(Limit lim)
        {
            if (lim.Manual)
            {
                lim.Src.Text = L.T("manuell");
                lim.Src.BackColor = Color.FromArgb(255, 232, 140); lim.Src.ForeColor = Color.Black;
                lim.Num.BackColor = Color.FromArgb(255, 246, 200);
                lim.Reset.Visible = true;
                UiUtil.Hint(tip, lim.Src, L.F("Von Hand geändert. Aus den Archivzielen ergäbe sich {0}.", lim.Auto.ToString("N0")) + "\n\n" + lim.Why + "\n\n" + L.T("↺ stellt diesen Wert wieder her."));
            }
            else
            {
                lim.Src.Text = lim.Source;
                lim.Src.BackColor = Color.Transparent; lim.Src.ForeColor = SystemColors.GrayText;
                lim.Num.BackColor = SystemColors.Window;
                lim.Reset.Visible = false;
                UiUtil.Hint(tip, lim.Src, lim.Why);
            }
        }

        /// <summary>
        /// Berechnet jeden Grenzwert aus den angekreuzten Archivzielen (strengstes Ziel gewinnt) und zeigt daneben die Herkunft.
        /// Von Hand geänderte Werte bleiben stehen und werden markiert. adopt = nach dem Laden eines Profils: Werte übernehmen, nur die Markierung bestimmen.
        /// </summary>
        void RecalcLimits(bool adopt)
        {
            if (limPath == null) return;
            Derive(limPath, adopt, 400, "", L.T("Keines der angekreuzten Archivziele begrenzt die Pfadlänge."),
                Tuple.Create(cbOne, 400), Tuple.Create(cbWin, 259), Tuple.Create(cbMac, 1024), Tuple.Create(cbLinux, 4096));
            Derive(limSize, adopt, 250, " GB", L.T("Keines der angekreuzten Archivziele begrenzt die Dateigröße."),
                Tuple.Create(cbOne, 250), Tuple.Create(cbDrop, 2048), Tuple.Create(cbGoogle, 5120), Tuple.Create(cbICloud, 50), Tuple.Create(cbFat, 4));
            Derive(limDepth, adopt, 100, "", L.T("Keines der angekreuzten Archivziele begrenzt die Ordnertiefe (Google Drive: 20 Ebenen in geteilten Ablagen)."),
                Tuple.Create(cbGoogle, 20));
            Derive(limName, adopt, NameDefault(), "", L.T("Hängt von keinem Archivziel ab: Technisch erlauben fast alle Ziele 255 Zeichen. Der Wert ist ein Praxiswert für gut lesbare Namen und kurze Pfade; die Vorgabe lässt sich unter dem Zahnrad ändern."));
            Derive(limItems, adopt, 9999, "", L.T("Hängt von keinem Archivziel ab. Die Vorgabe 9.999 hält Ordner auf allen Dateisystemen bedienbar; für SharePoint empfiehlt sich 5.000 (Listenansichtsschwelle)."));
            UpdateCritSummary();
        }

        void Derive(Limit lim, bool adopt, int fallback, string unit, string fallbackWhy, params Tuple<CheckBox, int>[] src)
        {
            var on = src.Where(s => s.Item1.Checked).ToList();
            if (on.Count > 0)
            {
                int min = on.Min(s => s.Item2);
                lim.Auto = min;
                lim.Source = "← " + string.Join(", ", on.Where(s => s.Item2 == min).Select(s => s.Item1.Text).ToArray());
                lim.Why = L.T("Angekreuzte Archivziele:") + "\n" +
                    string.Join("\n", on.Select(s => "• " + s.Item1.Text + ": " + s.Item2.ToString("N0") + unit).ToArray()) + "\n" +
                    L.F("Es gilt das strengste Ziel: {0}.", min.ToString("N0") + unit);
            }
            else
            {
                lim.Auto = fallback;
                lim.Source = L.T("Vorgabe");
                lim.Why = fallbackWhy + "\n" + L.F("Es gilt die Vorgabe {0}.", fallback.ToString("N0") + unit);
            }
            lim.Auto = Math.Max(lim.Num.Minimum, Math.Min(lim.Num.Maximum, lim.Auto));
            if (adopt) lim.Manual = lim.Num.Value != lim.Auto;
            else if (!applyingProfile && !lim.Manual) SetLimit(lim, lim.Auto);
            ShowSrc(lim);
        }

        void ShowTargetInfo()
        {
            CheckBox[] boxes = TargetBoxes();
            using (var f = new TargetInfoForm(boxes.Select(c => c.Checked).ToArray(), boxes.Select(c => c.Text).ToArray()))
                f.ShowDialog(this);
        }

        // ---------- Funktionsauswahl ----------
        /// <summary>Eintrag der Funktionsauswahl: Funktion, Gruppenüberschrift oder Umschalter „Weitere/Weniger Funktionen“.</summary>
        sealed class FnItem
        {
            public readonly string Text, Hint;
            public readonly Fn? Fn;
            public string Short = "";
            public bool Undo, Header, More, Less;
            public FnItem(string text, Fn? fn, string hint) { Text = text; Fn = fn; Hint = hint; }
            public override string ToString() { return Text; }
        }

        readonly Dictionary<Fn, FnItem> fnDefs = new Dictionary<Fn, FnItem>();
        FnItem fnPlaceholder, fnUndo, fnMore, fnLess;
        /// <summary>fnShowAll: in dieser Sitzung aufgeklappt. fnGrouped: Liste zeigt gerade alle Funktionen mit Überschriften.</summary>
        bool fnShowAll, fnGrouped, fnSwitching;
        int fnLastIndex;
        /// <summary>Häufig gebrauchte Funktionen. Das Audit steht nicht in der Auswahl, sondern als eigener Knopf in Bereich ①.</summary>
        static readonly Fn[] FnFrequent = { Fn.Delete, Fn.Repair, Fn.Paths, Fn.Names };

        void AddFn(string text, Fn fn, string shortText, string hint)
        {
            var it = new FnItem(L.T(text), fn, hint);
            it.Short = shortText;
            fnDefs[fn] = it;
        }

        void DefineFns()
        {
            fnPlaceholder = new FnItem(L.T("– Funktion wählen –"), null, "Erst die Funktion wählen, dann die dazu passenden Optionen setzen und starten. Die Optionen erscheinen nur, wenn sie für die gewählte Funktion gelten.");
            fnMore = new FnItem(L.T("Weitere Funktionen anzeigen…"), null, "") { More = true };
            fnLess = new FnItem(L.T("Weniger Funktionen anzeigen"), null, "") { Less = true };
            fnUndo = new FnItem(L.T("Rückgängig…"), null, "Nimmt Umbenennungen, Verschiebungen, Quarantäne und angepasste Verweise eines früheren Laufs anhand der CSV-Datei zurück.") { Undo = true };
            fnUndo.Short = "Nimmt die Änderungen eines früheren Laufs anhand seiner Ergebnisdatei zurück.";
            AddFn("Prüfe auf geschützte oder beschädigte Dateien", Fn.Content, "Findet Dateien mit Kennwort, verschlüsselte PDFs, beschädigte Dateien und Dateien, deren Inhalt nicht zur Endung passt.",
                "Liest den Anfang (bei PDF auch das Ende) jeder Datei und meldet, was sich später im Archiv nicht mehr öffnen lässt:\n" +
                "• Office-, OpenDocument- und ZIP-Dateien mit Kennwort\n" +
                "• verschlüsselte PDFs (Kennwort oder Rechteschutz – PDF/A verbietet das)\n" +
                "• beschädigte Office-Dateien und Dateien, die nur aus Nullbytes bestehen\n" +
                "• Dateien, deren Inhalt nicht zur Endung passt (z. B. eine „PDF“, die keine ist)\n" +
                "Ändert nichts. Nur online vorhandene Dateien werden übersprungen, außer die Option dazu ist angekreuzt.");
            AddFn("Prüfe Verweise auf Dateien", Fn.Refs, "Listet Excel-Verknüpfungen, Hyperlinks und Verknüpfungsdateien auf und repariert auf Wunsch Verweise ins Leere.",
                "Sucht in Office-Dateien (.xlsx, .docx, .pptx usw.) nach Excel-Verknüpfungen zwischen Arbeitsmappen, Hyperlinks und anderen Verweisen auf Dateien sowie in Verknüpfungen (.lnk, .url) und listet sie auf:\n" +
                "• „Verweis ins Leere“: das Ziel existiert nicht mehr\n" +
                "• „Verweis auf Datei im Ordner“: bricht, wenn das Ziel umbenannt oder verschoben wird\n" +
                "• „Verweis außerhalb des Ordners“: zeigt aus dem Archiv heraus und funktioniert am Archivziel vermutlich nicht\n" +
                "Für Verweise ins Leere schlägt das Programm ein neues Ziel vor, wenn im Ordner genau eine Datei gleichen Namens liegt; bestätigte Vorschläge werden ins Dokument geschrieben (Original vorher in die Quarantäne).");
            AddFn("Finde inhaltlich gleiche Dateien", Fn.Dups, "Findet Dateien mit genau gleichem Inhalt; Sie wählen, welche Kopie bleibt.",
                "Findet Dateien mit genau gleichem Inhalt – unabhängig von Name, Datum und Ordner. Verglichen wird erst die Größe, dann Anfang und Ende, zuletzt die vollständige SHA-256-Prüfsumme; nur echte Doppel werden gemeldet.\n" +
                "Danach öffnet sich eine Liste je Gruppe: Sie legen fest, welche Datei bleibt (oder lassen das Programm nach Regel wählen: älteste, neueste, kürzester Pfad). Die übrigen kommen in die Quarantäne oder werden – mit „Endgültig löschen“ – gelöscht. Je Gruppe bleibt immer mindestens eine Datei erhalten.");
            AddFn("Entferne leere Ordner", Fn.Empty, "Entfernt Ordner ohne Dateien und Unterordner.",
                "Entfernt Ordner, die weder Dateien noch Unterordner enthalten. Wird dadurch der übergeordnete Ordner leer, wird er ebenfalls entfernt (nie der zu bearbeitende Ordner selbst). Die Ordner wandern in die Quarantäne, außer „Endgültig löschen“ ist angekreuzt.");
            AddFn("Entferne Datenmüll", Fn.Delete, "Entfernt Sperr-, Temp- und Systemdateien, die im Archiv nichts verloren haben.",
                "Entfernt Datenmüll, den Betriebssysteme und Programme nebenbei anlegen und der im Archiv nichts verloren hat:\n" +
                "• Windows: Thumbs.db (Vorschaubilder), desktop.ini (Ordneransicht)\n" +
                "• macOS: .DS_Store (Finder-Ansicht), ._Name (Begleitdateien mit Mac-Metadaten, entstehen auf Nicht-Mac-Laufwerken)\n" +
                "• Office: ~$Name (Sperrdatei einer geöffneten Datei), .lock, .tmp/.temp\n" +
                "• SharePoint/FrontPage: _vti_-Ordner\n" +
                "OneDrive verweigert mehrere dieser Namen ganz. Die Dateien wandern in den Quarantäne-Ordner, außer „Endgültig löschen“ ist angekreuzt.");
            AddFn("Repariere Namen", Fn.Repair, "Ersetzt unzulässige Zeichen, löst reservierte und doppelte Namen auf und vereinheitlicht Umlaute.",
                "Macht Namen für alle Ziele zulässig:\n" +
                "• ersetzt die unter Windows und OneDrive verbotenen Zeichen \\ / : * ? \" < > |\n" +
                "• entfernt Leerzeichen am Anfang sowie Leerzeichen und Punkte am Ende (Windows schneidet sie stillschweigend ab, die Datei ist dann nicht mehr ansprechbar)\n" +
                "• benennt reservierte Namen wie CON, PRN, AUX, NUL, COM1, LPT1 um\n" +
                "• wandelt Umlaute aus der Mac-Kodierung (NFD: „u“ plus Trema als zwei Zeichen) in die Windows-übliche Form (NFC: ein Zeichen) um – sonst sehen zwei Namen gleich aus, gelten aber als verschieden\n" +
                "• löst Namen auf, die sich nur in Groß-/Kleinschreibung unterscheiden und unter Windows, macOS und OneDrive kollidieren\n" +
                "Jede Umbenennung wird in der CSV protokolliert und lässt sich zurücknehmen.");
            AddFn("Ändere überlange Pfade", Fn.Paths, "Kürzt Ordner- und Dateinamen, bis jeder Pfad unter „Max. Pfadlänge“ liegt.",
                "Kürzt Ordner- und Dateinamen, bis der Gesamtpfad unter „Max. Pfadlänge“ liegt (z. B. 259 für Windows, 400 für OneDrive). Gekürzt wird sinnerhaltend über die Abkürzungsliste, Datumsangaben und das Weglassen von Füllwörtern; die Dateiendung bleibt erhalten. Wird ein Ordner gekürzt, verkürzt das alle Pfade darunter.");
            AddFn("Ändere überlange Dateinamen", Fn.Names, "Kürzt Dateinamen sinnerhaltend auf „Max. Dateiname“ Zeichen.",
                "Kürzt Dateinamen auf „Max. Dateiname“ Zeichen (ohne Endung). Gekürzt wird sinnerhaltend über die Abkürzungsliste, Datumsangaben und das Weglassen von Füllwörtern; die Dateiendung bleibt erhalten.");
            AddFn("Bearbeite übergroße Dateien", Fn.Big, "Zeigt Dateien über „Max. Dateigröße“ und lässt sie löschen oder verschieben.",
                "Zeigt alle Dateien über „Max. Dateigröße“ (z. B. über 4 GB bei FAT32 oder 250 GB bei OneDrive) und lässt sie einzeln löschen oder an einen anderen Ort verschieben. Beim Verschieben auf ein anderes Laufwerk wird kopiert, per SHA-256-Prüfsumme verglichen und erst dann das Original entfernt.");
            AddFn("Erstelle Prüfsummenliste", Fn.Manifest, "Speichert für jede Datei die SHA-256-Prüfsumme als Nachweis, dass das Archiv vollständig und unverändert ist.",
                "Berechnet für jede Datei die SHA-256-Prüfsumme und speichert die Liste als .sha256-Datei im Ordner für die Ergebnisdateien. Das ist der Nachweis, dass das Archiv vollständig und unverändert ist: Nach dem Hochladen oder Kopieren lässt sich damit prüfen, ob am Ziel jede Datei angekommen ist und kein Bit verändert wurde.\n" +
                "Das Format („Prüfsumme *Pfad“) lesen auch andere Programme, z. B. 7-Zip oder sha256sum unter Linux und macOS.");
            AddFn("Prüfe gegen Prüfsummenliste", Fn.Verify, "Vergleicht den Ordner mit einer früher erstellten Prüfsummenliste.",
                "Vergleicht den eingetragenen Ordner mit einer früher erstellten Prüfsummenliste (.sha256) – zum Beispiel die Kopie am Archivziel oder den synchronisierten Cloud-Ordner. Gemeldet werden fehlende Dateien, Dateien mit verändertem Inhalt und Dateien, die nicht in der Liste stehen. Ändert nichts.");
            // Breite nach dem längsten Eintrag – gemessen mit den Schriften des Fensters (das Feld hängt noch nicht am Fenster)
            var all = fnDefs.Values.Concat(new[] { fnPlaceholder, fnMore, fnLess, fnUndo });
            using (var g = cmbFn.CreateGraphics())
                foreach (FnItem it in all) cmbFn.Width = Math.Max(cmbFn.Width, TextRenderer.MeasureText(g, it.Text, boldFont).Width + 14 + 30);
            cmbFn.DropDownWidth = cmbFn.Width;
        }

        FnItem FnHeader(string text) { return new FnItem(L.T(text), null, "") { Header = true }; }

        /// <summary>Füllt die Auswahl: zusammengeklappt nur die häufigen Funktionen, aufgeklappt alle nach Aufgaben gruppiert.</summary>
        void BuildFnList()
        {
            var cur = cmbFn.SelectedItem as FnItem;
            bool always = Settings.GetBool("AlleFunktionen", false);
            bool all = fnShowAll || always;
            fnGrouped = all;
            fnSwitching = true;
            cmbFn.BeginUpdate();
            cmbFn.Items.Clear();
            cmbFn.Items.Add(fnPlaceholder);
            if (!all)
            {
                foreach (Fn f in FnFrequent) cmbFn.Items.Add(fnDefs[f]);
                cmbFn.Items.Add(fnMore);
                cmbFn.Items.Add(fnUndo);
            }
            else
            {
                cmbFn.Items.Add(FnHeader("Prüfen"));
                foreach (Fn f in new[] { Fn.Content, Fn.Refs }) cmbFn.Items.Add(fnDefs[f]);
                cmbFn.Items.Add(FnHeader("Bereinigen"));
                foreach (Fn f in new[] { Fn.Delete, Fn.Empty, Fn.Dups, Fn.Big }) cmbFn.Items.Add(fnDefs[f]);
                cmbFn.Items.Add(FnHeader("Umbenennen"));
                foreach (Fn f in new[] { Fn.Repair, Fn.Paths, Fn.Names }) cmbFn.Items.Add(fnDefs[f]);
                cmbFn.Items.Add(FnHeader("Nachweis"));
                foreach (Fn f in new[] { Fn.Manifest, Fn.Verify }) cmbFn.Items.Add(fnDefs[f]);
                cmbFn.Items.Add(FnHeader("Zurücknehmen"));
                cmbFn.Items.Add(fnUndo);
                if (!always) cmbFn.Items.Add(fnLess);
            }
            int idx = cur != null ? cmbFn.Items.IndexOf(cur) : -1;
            cmbFn.SelectedIndex = idx >= 0 ? idx : 0;
            fnLastIndex = cmbFn.SelectedIndex;
            cmbFn.EndUpdate();
            fnSwitching = false;
            UpdateFnOptions();
        }

        void OnFnSelected(object s, EventArgs e)
        {
            if (fnSwitching) return;
            var it = cmbFn.SelectedItem as FnItem;
            if (it != null && it.Header)
            {
                // Überschriften sind nicht wählbar: in Bewegungsrichtung zur nächsten Funktion springen
                int i = cmbFn.SelectedIndex, j = i + (i >= fnLastIndex ? 1 : -1);
                if (j < 0 || j >= cmbFn.Items.Count || ((FnItem)cmbFn.Items[j]).Header) j = fnLastIndex;
                fnSwitching = true; cmbFn.SelectedIndex = j; fnSwitching = false;
                it = cmbFn.SelectedItem as FnItem;
            }
            if (it != null && (it.More || it.Less))
            {
                fnShowAll = it.More;
                fnSwitching = true; cmbFn.SelectedIndex = Math.Min(fnLastIndex, cmbFn.Items.Count - 1); fnSwitching = false;
                BeginInvoke((Action)delegate { BuildFnList(); if (fnShowAll) { cmbFn.Focus(); cmbFn.DroppedDown = true; } });
                return;
            }
            fnLastIndex = cmbFn.SelectedIndex;
            UpdateFnOptions();
        }

        void DrawFnItem(object s, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= cmbFn.Items.Count) return;
            var it = (FnItem)cmbFn.Items[e.Index];
            bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool sel = (e.State & DrawItemState.Selected) != 0 && !it.Header;
            using (var bg = new SolidBrush(sel ? SystemColors.Highlight : SystemColors.Window)) e.Graphics.FillRectangle(bg, e.Bounds);
            Font f = it.Header ? boldFont : (it.More || it.Less) ? italicFont : Font;
            Color c = sel ? SystemColors.HighlightText
                : !cmbFn.Enabled ? SystemColors.GrayText
                : it.Header ? Color.FromArgb(0, 70, 140)
                : (it.More || it.Less) ? Color.FromArgb(0, 102, 204)
                : SystemColors.ControlText;
            int indent = !edit && fnGrouped && (it.Fn != null || it.Undo) ? 14 : 0;
            var r = new Rectangle(e.Bounds.X + 3 + indent, e.Bounds.Y, e.Bounds.Width - 3 - indent, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, it.Text, f, r, c, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (sel && edit) e.DrawFocusRectangle();
        }

        /// <summary>
        /// Nach der Funktionswahl: passende Optionen und ggf. den Quarantäne-Ordner einblenden, die Funktion kurz beschreiben,
        /// anzeigen ob sie etwas ändert, und die für sie maßgeblichen Grenzwerte hervorheben.
        /// </summary>
        void UpdateFnOptions()
        {
            if (sec3 == null) return;
            var it = cmbFn.SelectedItem as FnItem;
            Fn? fn = it == null ? null : it.Fn;
            bool undo = it != null && it.Undo, any = fn != null || undo;
            fnPanelSuspend(true);
            bool rename = fn == Fn.Repair || fn == Fn.Paths || fn == Fn.Names;
            cbImmediate.Visible = rename;
            cbRefs.Visible = rename;
            cbAi.Visible = fn == Fn.Paths || fn == Fn.Names;
            lnkAbbr.Visible = fn == Fn.Paths || fn == Fn.Names;
            cbPermanent.Visible = fn == Fn.Delete || fn == Fn.Big || fn == Fn.Dups || fn == Fn.Empty;
            cbZero.Visible = fn == Fn.Delete;
            cbOnline.Visible = IsContentFn(fn);
            bool perm = cbPermanent.Visible && cbPermanent.Checked;

            sec3.Show(lblFnDesc, any);
            lblFnDesc.Text = any ? L.T(it.Short) : "";
            UiUtil.Hint(tip, lblFnDesc, it == null ? "" : it.Hint);

            // Ändert die Funktion etwas? Kennzeichnung und Beschriftung des Startknopfs
            bool readOnly = fn == Fn.Toxic || fn == Fn.Content || fn == Fn.Manifest || fn == Fn.Verify;
            string badgeHint;
            if (!any) { lblBadge.Text = ""; btnRun.Text = L.T("Ausführen…"); badgeHint = ""; }
            else if (readOnly)
            {
                lblBadge.Text = "✔ " + L.T("ändert nichts"); lblBadge.ForeColor = Color.FromArgb(20, 125, 45);
                btnRun.Text = L.T(fn == Fn.Manifest ? "Erstellen" : "Prüfen");
                badgeHint = fn == Fn.Manifest ? "Liest nur. Gespeichert wird allein die Prüfsummenliste im Ordner für die Ergebnisdateien." : "Liest nur – im Ordner wird nichts verändert.";
            }
            else if (rename && cbImmediate.Checked)
            {
                lblBadge.Text = "⚠ " + L.T("benennt ohne Einzelprüfung um"); lblBadge.ForeColor = Color.FromArgb(185, 30, 30);
                btnRun.Text = L.T("Ausführen…");
                badgeHint = "Nach einer einzigen Sammelrückfrage wird sofort umbenannt. Jede Umbenennung steht in der Ergebnisdatei und lässt sich mit „Rückgängig…“ zurücknehmen.";
            }
            else if (perm)
            {
                lblBadge.Text = "⚠ " + L.T("löscht endgültig – nach Rückfrage"); lblBadge.ForeColor = Color.FromArgb(185, 30, 30);
                btnRun.Text = L.T("Ausführen…");
                badgeHint = "Nach der Rückfrage wird endgültig gelöscht – das lässt sich nicht rückgängig machen.";
            }
            else
            {
                lblBadge.Text = "● " + L.T("ändert erst nach Rückfrage"); lblBadge.ForeColor = Color.FromArgb(190, 105, 0);
                btnRun.Text = L.T("Ausführen…");
                badgeHint = "Zeigt zuerst, was geändert würde, und fragt vor jeder Änderung nach. Alle Änderungen stehen in der Ergebnisdatei und lassen sich mit „Rückgängig…“ zurücknehmen (außer endgültig gelöschte Dateien).";
            }
            UiUtil.Hint(tip, lblBadge, badgeHint);
            UpdateLimitFocus(fn, any ? it.Text : null);
            fnPanelSuspend(false);
            btnRun.Enabled = !busy && any;
            string hint = it == null ? "" : it.Hint;
            UiUtil.Hint(tip, cmbFn, any ? hint : "Erst die Funktion wählen, dann die dazu passenden Optionen setzen und starten. Häufig gebrauchte Funktionen stehen oben; die übrigen öffnet „Weitere Funktionen anzeigen…“ (dauerhaft: Zahnrad → „Alle Funktionen immer anzeigen“).");
            UiUtil.Hint(tip, btnRun, any ? L.T("Startet die gewählte Funktion:") + " " + it.Text + "\n\n" + L.T(hint) : "Zuerst links eine Funktion wählen.");
        }

        /// <summary>Hebt die Grenzwerte hervor, die für die gewählte Funktion zählen; die übrigen treten zurück.</summary>
        void UpdateLimitFocus(Fn? fn, string fnText)
        {
            if (limPath == null) return;
            Limit[] rel = null;
            bool none = false, noTargets = false;
            if (fn == Fn.Paths) rel = new[] { limPath };
            else if (fn == Fn.Names) rel = new[] { limName };
            else if (fn == Fn.Big) rel = new[] { limSize };
            else if (fn == Fn.Delete || fn == Fn.Repair || fn == Fn.Empty) none = true;
            else if (IsContentFn(fn)) { none = true; noTargets = true; }
            foreach (Limit l in Limits())
            {
                bool hi = rel != null && rel.Contains(l);
                l.Lbl.Font = hi ? boldFont : Font;
                l.Lbl.ForeColor = hi || (rel == null && !none) ? SystemColors.ControlText : SystemColors.GrayText;
                if (l.Sum != null) { l.Sum.Font = l.Lbl.Font; l.Sum.ForeColor = l.Lbl.ForeColor; }
            }
            lblSumTargets.ForeColor = noTargets ? SystemColors.GrayText : SystemColors.ControlText;
            lblSumPrefix.ForeColor = fn == Fn.Paths || (rel == null && !none) ? SystemColors.ControlText : SystemColors.GrayText;
            bool prefixOn = fn == Fn.Paths || (rel == null && !none);
            lblPrefix.Font = fn == Fn.Paths ? boldFont : Font;
            lblPrefix.ForeColor = prefixOn ? SystemColors.ControlText : SystemColors.GrayText;
            foreach (CheckBox c in TargetBoxes()) c.ForeColor = noTargets ? SystemColors.GrayText : SystemColors.ControlText;
            lblLimitNote.Text = fnText == null ? ""
                : rel != null ? L.F("Für „{0}“ zählt der hervorgehobene Wert.", fnText)
                : noTargets ? L.F("Für „{0}“ spielen Archivziel und Grenzwerte keine Rolle.", fnText)
                : none ? L.F("Für „{0}“ spielen die Grenzwerte keine Rolle.", fnText)
                : "";
            lblSumNote.Text = lblLimitNote.Text;
            if (sec2 != null && critOpen) sec2.Show(lblLimitNote, lblLimitNote.Text.Length > 0);
        }

        void fnPanelSuspend(bool on)
        {
            if (cmbFn.Parent == null) return;
            if (on) cmbFn.Parent.SuspendLayout(); else cmbFn.Parent.ResumeLayout(true);
        }

        void RunSelected()
        {
            var it = cmbFn.SelectedItem as FnItem;
            if (it == null || busy || BackupBlocks()) return;
            if (it.Undo) StartUndo();
            else if (it.Fn != null) Start(it.Fn.Value);
        }

        // ---------- Schnellaktion für die links gewählten Befunde ----------
        void UpdateQuick(string cat, string prob)
        {
            quickRecs = null; quickKind = 0;
            btnQuick.Visible = false;
            if (busy || cat == null || shown == null || scan == null || scanRoot == null) return;
            if (shown.Any(r => r.Cat == C.ResOk || r.Cat == C.ResErr || r.Cat == C.ResSkip)) return;
            var sel = shown.Where(r => r.Cat == cat && (prob == null || r.Problem == prob)).ToList();
            if (sel.Count == 0) return;
            string text, n = sel.Count.ToString("N0");
            bool one = sel.Count == 1;
            if (prob == P.LongName) { quickKind = 1; text = one ? L.T("Diesen Dateinamen kürzen…") : L.F("Diese {0} Dateinamen kürzen…", n); }
            else if (cat == C.Name) { quickKind = 2; text = one ? L.T("Diesen Namen reparieren…") : L.F("Diese {0} Namen reparieren…", n); }
            else if (cat == C.Junk) { quickKind = 3; text = one ? L.T("Diesen Eintrag in Quarantäne verschieben…") : L.F("Diese {0} Einträge in Quarantäne verschieben…", n); }
            else if (prob == P.EmptyDir) { quickKind = 3; text = one ? L.T("Diesen leeren Ordner in Quarantäne verschieben…") : L.F("Diese {0} leeren Ordner in Quarantäne verschieben…", n); }
            else return;
            quickRecs = sel;
            btnQuick.Text = text;
            btnQuick.Visible = true;
        }

        void RunQuick()
        {
            if (busy || quickRecs == null || BackupBlocks()) return;
            var sel = quickRecs;
            switch (quickKind)
            {
                case 1: ShortenSelected(sel); break;
                case 2: RepairSelected(sel); break;
                case 3: DeleteSelected(sel, false); break;
            }
        }

        void ApplyProfiles() { RecalcLimits(false); }

        static bool IsContentFn(Fn? fn)
        {
            return fn == Fn.Content || fn == Fn.Refs || fn == Fn.Dups || fn == Fn.Manifest || fn == Fn.Verify;
        }

        static int NameDefault()
        {
            int v;
            return int.TryParse(Settings.Get("VorgabeDateiname", "50"), out v) && v >= 8 && v <= 255 ? v : 50;
        }

        // ---------- Grenzwert-Profile ----------
        CheckBox[] TargetBoxes() { return new[] { cbOne, cbDrop, cbGoogle, cbICloud, cbWin, cbMac, cbLinux, cbFat }; }

        void FillProfiles()
        {
            string text = cmbProfile.Text;
            cmbProfile.Items.Clear();
            foreach (string n in Settings.Get("Profile", "").Split('|').Where(s => s.Length > 0)) cmbProfile.Items.Add(n);
            cmbProfile.Text = text;
        }

        void SaveProfile()
        {
            string name = cmbProfile.Text.Trim().Replace("|", "").Replace("=", "");
            if (name.Length == 0) { UiUtil.Box(this, "Bitte zuerst im Feld „Profil“ einen Namen eintragen.", "Profil", MessageBoxButtons.OK, MessageBoxIcon.Information); cmbProfile.Focus(); return; }
            if (Settings.ReadOnly) return;
            string v = CritState();
            var names = Settings.Get("Profile", "").Split('|').Where(s => s.Length > 0 && !string.Equals(s, name, StringComparison.OrdinalIgnoreCase)).ToList();
            names.Add(name);
            Settings.Set("Profile", string.Join("|", names.OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase).ToArray()));
            Settings.Set("Profil." + name, v);
            Settings.Set("LetztesProfil", name);
            Settings.Save();
            FillProfiles();
            cmbProfile.Text = name;
            lblStatus.Text = L.F("Profil „{0}“ gespeichert.", name);
        }

        void LoadProfile(string name)
        {
            if (!ApplyCrit(Settings.Get("Profil." + name, ""))) return;
            cmbProfile.Text = name;
            if (!Settings.ReadOnly) { Settings.Set("LetztesProfil", name); Settings.Save(); }
            lblStatus.Text = L.F("Profil „{0}“ geladen.", name);
        }

        /// <summary>Archivziele, Grenzwerte und Ablageordner als Zeichenkette – das Format der Profile.</summary>
        string CritState()
        {
            return string.Join("", TargetBoxes().Select(c => c.Checked ? "1" : "0").ToArray()) + "|" + numPath.Value + "|" + numName.Value + "|" + numSize.Value + "|" +
                numItems.Value + "|" + numDepth.Value + "|" + txtPrefix.Text.Trim();
        }

        /// <summary>Stellt einen mit CritState gespeicherten Stand wieder her (Profil laden, „Abbrechen“ bei den Kriterien).</summary>
        bool ApplyCrit(string v)
        {
            string[] a = (v ?? "").Split('|');
            if (a.Length < 7 || a[0].Length != 8) return false;
            applyingProfile = true;
            try
            {
                CheckBox[] boxes = TargetBoxes();
                for (int i = 0; i < 8; i++) boxes[i].Checked = a[0][i] == '1';
                NumericUpDown[] nums = { numPath, numName, numSize, numItems, numDepth };
                for (int i = 0; i < nums.Length; i++)
                {
                    decimal d;
                    if (decimal.TryParse(a[i + 1], out d)) nums[i].Value = Math.Max(nums[i].Minimum, Math.Min(nums[i].Maximum, d));
                }
                txtPrefix.Text = string.Join("|", a.Skip(6).ToArray());
            }
            finally { applyingProfile = false; }
            RecalcLimits(true);
            return true;
        }

        void DeleteProfile()
        {
            string name = cmbProfile.Text.Trim();
            if (Settings.Get("Profil." + name, "").Length == 0) { UiUtil.Box(this, "Bitte zuerst ein gespeichertes Profil auswählen.", "Profil", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (UiUtil.Box(this, L.F("Profil „{0}“ löschen?", name), "Profil", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes || Settings.ReadOnly) return;
            Settings.Set("Profile", string.Join("|", Settings.Get("Profile", "").Split('|').Where(s => s.Length > 0 && !string.Equals(s, name, StringComparison.OrdinalIgnoreCase)).ToArray()));
            Settings.Remove("Profil." + name);
            if (string.Equals(Settings.Get("LetztesProfil", ""), name, StringComparison.OrdinalIgnoreCase)) Settings.Remove("LetztesProfil");
            Settings.Save();
            cmbProfile.Text = "";
            FillProfiles();
        }

        void OnDragEnter(object s, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        }

        void OnDragDrop(object s, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;
            string p = files[0];
            try { if (File.Exists(p)) p = Path.GetDirectoryName(p); } catch (Exception) { }
            txtPath.Text = p;
        }

        // ---------- Pfadprüfung ----------
        void SetState(PathCheck pc, bool pending)
        {
            if (pc == null || pc.Empty)
            {
                lblState.Text = pending && txtPath.Text.Trim().Length > 0 ? "…" : "";
                lblState.ForeColor = Color.Gray; lblState.Cursor = Cursors.Default;
                UiUtil.Hint(tip, lblState, pending ? "Pfad wird geprüft …" : "");
            }
            else if (pc.Issues.Count == 0)
            {
                lblState.Text = "✔"; lblState.ForeColor = Color.FromArgb(22, 140, 50); lblState.Cursor = Cursors.Default;
                UiUtil.Hint(tip,lblState, "Pfad ist in Ordnung: vorhanden, lesbar und beschreibbar.");
            }
            else
            {
                lblState.Text = "⚠"; lblState.ForeColor = Color.FromArgb(225, 160, 0); lblState.Cursor = Cursors.Hand;
                UiUtil.Hint(tip,lblState, "Es gibt ein Problem mit diesem Pfad – anklicken für Details.");
            }
        }

        void ValidateAsync()
        {
            string text = txtPath.Text;
            string clean = text.Trim().Trim('"').Trim();
            if (clean != text && clean.Length > 0 && text.IndexOf('"') >= 0) { txtPath.Text = clean; return; }
            int seq = ++valSeq;
            ThreadPool.QueueUserWorkItem(delegate
            {
                PathCheck pc;
                try { pc = PathCheck.Validate(text); }
                catch (Exception ex) { pc = new PathCheck(); pc.Issues.Add(L.F("Der Pfad konnte nicht geprüft werden: {0}", ex.Message)); }
                CachedScan cs = pc.CanScan ? ScanCache.Load(pc.Path) : null;
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (seq != valSeq || IsDisposed) return;
                        check = pc; checkedText = text;
                        SetState(pc, false);
                        cached = cs;
                        OfferCached();
                    });
                }
                catch (Exception) { }
            });
        }

        void ShowPathDetails()
        {
            if (check == null || check.Empty || check.Issues.Count == 0) return;
            string msg = L.T("Mit dem angegebenen Ordner gibt es folgende Probleme:") + "\r\n\r\n";
            foreach (string s in check.Issues) msg += "• " + L.T(s) + "\r\n\r\n";
            if (check.CanScan && !check.CanModify) msg += L.T("Prüfen ist möglich, Ändern nicht.");
            else if (!check.CanScan) msg += L.T("Solange das nicht behoben ist, kann der Ordner nicht geprüft werden.");
            UiUtil.Box(this, msg.TrimEnd(), "Pfadprüfung", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        bool EnsurePath(bool modifying)
        {
            valTimer.Stop();
            if (check == null || checkedText != txtPath.Text)
            {
                valSeq++;
                Cursor = Cursors.WaitCursor;
                try { check = PathCheck.Validate(txtPath.Text); checkedText = txtPath.Text; }
                finally { Cursor = Cursors.Default; }
                SetState(check, false);
            }
            if (check.Empty)
            {
                UiUtil.Box(this, "Bitte zuerst den zu bearbeitenden Ordner angeben.", "Ordner fehlt", MessageBoxButtons.OK, MessageBoxIcon.Information);
                txtPath.Focus();
                return false;
            }
            if (!check.CanScan || (modifying && !check.CanModify)) { ShowPathDetails(); return false; }
            return true;
        }

        // ---------- Sicherung: Umschaltung, gemeinsame Statuszeile, gegenseitiger Ausschluss ----------

        /// <summary>„Prüfen“ oder „Sichern“ zeigen; remember: die Wahl in der ini merken (Ansicht). Den Bereich „Sichern“ zu
        /// zeigen, liest Aufträge und Verlauf neu.</summary>
        void ShowView(bool backup, bool remember)
        {
            viewSwitch.Backup = backup;
            checkPanel.Visible = !backup;
            backupView.Visible = backup;
            if (backup) backupView.Activate();
            if (remember && !Settings.ReadOnly)
            {
                Settings.Set(@"Ansicht", backup ? @"sichern" : @"pruefen");
                Settings.Save();
            }
        }

        /// <summary>Läuft oder wartet eine Sicherung? Dann startet keine Prüf-Funktion – mit Meldung statt stiller Sperre.</summary>
        bool BackupBlocks()
        {
            if (!backupQueue.Busy) return false;
            UiUtil.Box(this, "Eine Sicherung läuft – bitte warten oder abbrechen.", "Prüfen", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }

        void CancelClicked()
        {
            if (busy) { progress.Cancel = true; lblStatus.Text = L.T("Wird abgebrochen …"); return; }
            var cur = backupQueue.Current;
            if (cur == null) return;
            backupCancelled = cur;
            backupQueue.CancelCurrent();
            lblStatus.Text = L.T("Wird abgebrochen …");
        }

        /// <summary>Statuszeile, Balken und „Abbrechen“ dem Zustand der Warteschlange anpassen (Oberflächen-Thread). Ist sie
        /// leer, bleibt das Ergebnis des letzten Laufs stehen; wartet das Schließen auf das Ende des Laufs, schließt das Fenster.</summary>
        void UpdateBackupStatus()
        {
            if (IsDisposed || busy) return;
            if (backupQueue.Busy)
            {
                if (!backupShown)
                {
                    backupShown = true;
                    T(btnCancel, "Bricht den laufenden Sicherungslauf ab – gefahrlos: Der nächste Lauf setzt dort fort. Wartende Läufe bleiben in der Warteschlange.");
                }
                bar.Visible = true;
                btnCancel.Enabled = backupQueue.Current != null && !closeAfterBackup;
                lblStatus.Text = BackupProgressText();
                uiTimer.Start();
                return;
            }
            if (!backupShown) { if (closeAfterBackup) Close(); return; }
            backupShown = false;
            backupCancelled = null;
            bar.Visible = false; btnCancel.Enabled = false;
            uiTimer.Stop();
            T(btnCancel, "Bricht den laufenden Vorgang ab. Bereits ausgeführte Änderungen bleiben bestehen und stehen in der CSV-Datei.");
            lblStatus.Text = backupResult ?? L.T("Bereit");
            if (closeAfterBackup) Close();
        }

        string BackupProgressText()
        {
            if (closeAfterBackup) return L.T("Sicherung wird abgebrochen – danach wird das Programm beendet …");
            var items = backupQueue.Items;
            var cur = backupQueue.Current;
            if (cur != null && ReferenceEquals(cur, backupCancelled)) return L.T("Wird abgebrochen …");
            if (cur == null) return items.Count == 0 ? "" : BackupStatus.Progress(items[0], null, items.Count - 1);
            var p = backupQueue.Progress;
            return BackupStatus.Progress(cur, p != null ? p.Text : null, items.Count(i => !ReferenceEquals(i, cur)));
        }

        /// <summary>Fenster schließen während einer Sicherung: Rückfrage; bei Ja den Lauf abbrechen, die Warteschlange leeren und
        /// schließen, sobald der Lauf zu Ende ist (die Oberfläche bleibt dabei bedienbar, nur der Inhalt ist gesperrt).</summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (backupQueue.Busy)
            {
                // Windows fährt herunter: nicht warten (der nächste Lauf setzt fort)
                bool force = e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing;
                if (!closeAfterBackup && !force)
                {
                    // Bildschirmfotos fragen nicht
                    if (ShotFile == null && UiUtil.Box(this, "Sicherung läuft – abbrechen und beenden?", "Beenden", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    {
                        e.Cancel = true;
                        return;
                    }
                    closeAfterBackup = true;
                    backupView.Closing = true;
                    mainPanel.Enabled = false; viewSwitch.Enabled = false; btnCancel.Enabled = false;
                    backupQueue.CancelAll();
                    lblStatus.Text = BackupProgressText();
                }
                if (force) backupQueue.CancelAll();
                else { e.Cancel = true; return; }   // UpdateBackupStatus schließt, sobald die Warteschlange leer ist
            }
            base.OnFormClosing(e);
        }

        // ---------- Hintergrundarbeit ----------
        void SetBusy(bool on)
        {
            busy = on;
            foreach (Control b in fnButtons) b.Enabled = !on;
            cmbFn.Enabled = !on;
            if (!on) UpdateFnOptions();
            txtPath.Enabled = !on;
            btnQuick.Enabled = !on;
            btnCancel.Enabled = on; bar.Visible = on;
            if (on) uiTimer.Start(); else uiTimer.Stop();
        }

        void RunBg(string what, Action<Progress> work, Action done)
        {
            // eine Statuszeile, ein Vorgang: während einer Sicherung startet keine Prüfung (auch kein späterer Schritt)
            if (BackupBlocks()) return;
            progress = new Progress();
            what = L.T(what);
            progress.Text = what;
            lblStatus.Text = what;
            SetBusy(true);
            Progress p = progress;
            var t = new Thread(delegate ()
            {
                Exception error = null;
                try { work(p); } catch (Exception ex) { error = ex; }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        SetBusy(false);
                        if (error != null)
                        {
                            lblStatus.Text = L.T("Fehler") + ": " + error.Message;
                            UiUtil.Box(this, L.T("Der Vorgang wurde durch einen Fehler beendet:") + "\r\n\r\n" + error.Message, "Fehler", MessageBoxButtons.OK, MessageBoxIcon.Error);
                            return;
                        }
                        done();
                    });
                }
                catch (Exception) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        Options ReadOptions()
        {
            var o = new Options();
            o.Root = check.Path;
            ReadLimits(o);
            o.Exclude = QuarDir();
            return o;
        }

        /// <summary>Einstellungen wie beim Einlesen von basis (Ordner, Quarantäne, Tiefenprüfung), aber mit den Grenzwerten und Archivzielen von jetzt.</summary>
        Options LimitOptions(Options basis)
        {
            var o = new Options();
            o.Root = basis.Root; o.Exclude = basis.Exclude; o.Deep = basis.Deep;
            ReadLimits(o);
            return o;
        }

        void ReadLimits(Options o)
        {
            o.MaxPath = (int)numPath.Value; o.MaxName = (int)numName.Value; o.MaxItems = (int)numItems.Value; o.MaxDepth = (int)numDepth.Value;
            o.MaxSize = (long)numSize.Value << 30;
            o.PrefixLen = txtPrefix.Text.Trim().Length;
            if (o.PrefixLen > 0 && !txtPrefix.Text.Trim().EndsWith("/") && !txtPrefix.Text.Trim().EndsWith("\\")) o.PrefixLen++;
            o.ICloud = cbICloud.Checked;
            o.ByteNames = cbMac.Checked || cbLinux.Checked;
            // FAT32 fasst höchstens 4 GB minus 1 Byte je Datei
            if (cbFat.Checked && o.MaxSize >= (4L << 30)) o.MaxSize = (4L << 30) - 1;
        }

        // ---------- Neubewertung nach geänderten Grenzwerten oder Archivzielen ----------
        readonly System.Windows.Forms.Timer reevalTimer = new System.Windows.Forms.Timer { Interval = 400 };
        int reevalSeq;
        /// <summary>true, wenn die Tabelle gerade die Befundliste des Einlesens zeigt (nicht eine Ergebnis- oder Teilliste).</summary>
        bool shownScan;

        void ScheduleReeval()
        {
            if (scan == null) return;
            reevalTimer.Stop(); reevalTimer.Start();
        }

        bool CanReevaluate() { return scan != null && !scanStale && scan.Index != null && scanOpt != null && scanRoot != null; }

        /// <summary>Rechnet die Befundliste im Hintergrund mit den aktuellen Grenzwerten neu, ohne den Ordner zu lesen.</summary>
        void ReevaluateAsync()
        {
            if (scan == null || scanStale || scanOpt == null) return;
            Options o = LimitOptions(scanOpt);
            if (o.Key() == scanKey) return;
            if (scan.Index == null)
            {
                lblStatus.Text = L.T("Die Befundliste passt nicht mehr zu den Grenzwerten – zum Aktualisieren „Einlesen & Auditieren“ ausführen.");
                return;
            }
            int seq = ++reevalSeq;
            Scanner cur = scan;
            lblStatus.Text = L.T("Bewerte die Befundliste mit den geänderten Grenzwerten neu …");
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Rec> recs;
                try { recs = Scanner.Reevaluate(cur.Recs, cur.Index, o); }
                catch (Exception) { return; }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (seq != reevalSeq || busy || !ReferenceEquals(scan, cur) || IsDisposed) return;
                        ApplyReeval(cur, recs, o);
                    });
                }
                catch (Exception) { }
            });
        }

        /// <summary>Vor einer Funktion: Befundliste sofort auf die aktuellen Grenzwerte bringen, statt neu einzulesen. true = passt jetzt.</summary>
        bool ReevaluateNow(Options want)
        {
            if (scan == null || scanStale || !string.Equals(scanRoot, want.Root, StringComparison.OrdinalIgnoreCase)) return false;
            if (scanKey == want.Key()) return true;
            if (!CanReevaluate()) return false;
            Options o = LimitOptions(scanOpt);
            if (o.Key() != want.Key()) return false;   // anderer Ordner oder andere Quarantäne: neu einlesen
            reevalSeq++; reevalTimer.Stop();
            Cursor = Cursors.WaitCursor;
            try { ApplyReeval(scan, Scanner.Reevaluate(scan.Recs, scan.Index, o), o); }
            finally { Cursor = Cursors.Default; }
            return true;
        }

        void ApplyReeval(Scanner cur, List<Rec> recs, Options o)
        {
            var n = new Scanner(o, null);
            n.Recs = recs; n.Index = cur.Index; n.Files = cur.Files; n.Dirs = cur.Dirs; n.Bytes = cur.Bytes; n.Duration = cur.Duration;
            int before = cur.Recs.Count;
            scan = n; scanOpt = o; scanKey = o.Key(); cached = null;
            DateTime time = scanTime;
            ThreadPool.QueueUserWorkItem(delegate { ScanCache.Save(n, o, time); });
            if (shownScan)
            {
                ShowRecs(recs, ScanHeadline() + " · " + L.T("mit geänderten Grenzwerten neu bewertet"), true);
                shownScan = true;
            }
            lblStatus.Text = L.F("Mit den geänderten Grenzwerten neu bewertet – ohne neues Einlesen: {0} → {1} Befunde.", before.ToString("N0"), recs.Count.ToString("N0"));
        }

        static string FnName(Fn fn) { return L.T(FnKey(fn)); }

        static string FnKey(Fn fn)
        {
            switch (fn)
            {
                case Fn.Deep: return "Einlesen (Tiefenprüfung)";
                case Fn.Toxic: return "Audit";
                case Fn.Delete: return "Entferne Datenmüll";
                case Fn.Repair: return "Repariere Namen";
                case Fn.Paths: return "Ändere überlange Pfade";
                case Fn.Names: return "Ändere überlange Dateinamen";
                case Fn.Content: return "Prüfe auf geschützte oder beschädigte Dateien";
                case Fn.Refs: return "Prüfe Verweise auf Dateien";
                case Fn.Dups: return "Finde inhaltlich gleiche Dateien";
                case Fn.Empty: return "Entferne leere Ordner";
                case Fn.Manifest: return "Erstelle Prüfsummenliste";
                case Fn.Verify: return "Prüfe gegen Prüfsummenliste";
                default: return "Bearbeite übergroße Dateien";
            }
        }

        // ---------- Ablauf ----------
        void Start(Fn fn)
        {
            if (busy || BackupBlocks()) return;
            bool modifying = fn != Fn.Deep && fn != Fn.Toxic && fn != Fn.Content && fn != Fn.Manifest && fn != Fn.Verify;
            if (!EnsurePath(modifying)) return;
            Options opt = ReadOptions();
            opt.Deep = fn == Fn.Deep || (fn == Fn.Toxic && DeepOn());
            if (IsContentFn(fn)) { StartContent(fn, opt); return; }
            reevalSeq++;   // eine noch laufende Neubewertung im Hintergrund nicht mehr übernehmen
            // Grenzwerte geändert, aber derselbe Ordner: Liste neu bewerten statt neu einlesen
            bool reuse = modifying && scan != null && !scanStale && (scanKey == opt.Key() || ReevaluateNow(opt));
            // Gespeicherte Liste passt erst jetzt (Grenzwerte wurden nach der Pfadeingabe eingestellt) oder lässt sich passend neu bewerten?
            if (modifying && !reuse && cached != null && string.Equals(cached.Root, opt.Root, StringComparison.OrdinalIgnoreCase) &&
                (cached.Key == opt.Key() || (cached.Scan.Index != null && cached.Opt != null && LimitOptions(cached.Opt).Key() == opt.Key())))
            {
                UseCached(cached);
                reuse = ReevaluateNow(opt);
            }
            if (reuse && scanCached)
            {
                DialogResult dr = UiUtil.Box(this,
                    L.F("Die Befundliste dieses Ordners wurde am {0} eingelesen und seitdem gespeichert.", scanTime.ToString("g")) + "\r\n\r\n" +
                    L.T("Ja = mit dem gespeicherten Stand weiterarbeiten (sofort). Dateien, die es inzwischen nicht mehr gibt, werden übersprungen; neu hinzugekommene fehlen in der Liste.") + "\r\n" +
                    L.T("Nein = den Ordner jetzt neu einlesen."),
                    FnName(fn), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (dr == DialogResult.Cancel) return;
                if (dr == DialogResult.No) reuse = false;
                scanCached = false;
            }
            if (reuse) { AfterScan(fn, opt); return; }
            var sc = new Scanner(opt, null);
            DateTime when = DateTime.Now;
            RunBg(L.F("Durchsuche {0} …", opt.Root), delegate (Progress p)
            {
                sc = new Scanner(opt, p); sc.Run();
                when = DateTime.Now;
                if (!p.Cancel) { p.Text = L.T("Speichere Befundliste …"); ScanCache.Save(sc, opt, when); }
            }, delegate
            {
                if (progress.Cancel) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                scan = sc; scanKey = opt.Key(); scanRoot = opt.Root; scanStale = false; scanDeep = opt.Deep;
                scanTime = when; scanCached = false; cached = null; scanOpt = opt;
                if (!Settings.ReadOnly) { Settings.Set("LetzterOrdner", opt.Root); AddHistory(txtPath, PathHistKey, opt.Root); if (opt.PrefixLen > 0) AddHistory(txtPrefix, PrefixHistKey, txtPrefix.Text); }
                AfterScan(fn, opt);
            });
        }

        /// <summary>Übernimmt eine gespeicherte Befundliste als aktuellen Stand.</summary>
        void UseCached(CachedScan c)
        {
            scan = c.Scan; scanKey = c.Key; scanRoot = c.Root; scanStale = false; scanDeep = c.Deep;
            scanTime = c.Time; scanCached = true;
            if (c.Opt != null) scanOpt = c.Opt;
            else { scanOpt = ReadOptions(); scanOpt.Deep = c.Deep; }
        }

        /// <summary>
        /// Nach einer Aktion: Befundliste fortschreiben statt verwerfen. Nur die betroffenen Ordner werden neu gelesen;
        /// gelingt das nicht sicher, gilt die Liste als veraltet und der nächste Schritt liest neu ein.
        /// </summary>
        void UpdateScan(List<Rec> res)
        {
            if (scan == null || scanStale || scanOpt == null || scanRoot == null || res == null) { MarkStale(false); return; }
            var changed = res.Where(r => r.Cat != C.ResSkip).ToList();
            if (changed.Count == 0) return;   // nichts verändert: Liste stimmt weiter
            Scanner cur = scan, next = null;
            Options o = scanOpt;
            DateTime time = scanTime;
            string status = lblStatus.Text;
            // bis zum Abschluss gilt die Liste als veraltet – auch wenn das Programm dabei beendet wird
            MarkStale(false);
            RunBg("Schreibe Befundliste fort …", delegate (Progress p)
            {
                try
                {
                    MetaIndex idx;
                    List<Rec> recs = Scanner.Merge(cur.Recs, cur.Index, changed, o, p, out idx);
                    if (recs == null || p.Cancel) return;
                    var n = new Scanner(o, p);
                    n.Recs = recs; n.Index = idx; n.Files = cur.Files; n.Dirs = cur.Dirs; n.Bytes = cur.Bytes;
                    ScanCache.Save(n, o, time);
                    next = n;
                }
                catch (Exception) { next = null; }
            }, delegate
            {
                if (next == null)
                {
                    ScanCache.Drop(o.Root);
                    lblStatus.Text = status + " · " + L.T("Die Befundliste konnte nicht fortgeschrieben werden – der nächste Schritt liest den Ordner neu ein.");
                    return;
                }
                scan = next; scanStale = false; scanCached = false;
                lblStatus.Text = status + " · " + L.T("Befundliste fortgeschrieben – der nächste Schritt braucht kein neues Einlesen.");
            });
        }

        /// <summary>Nach der Pfadprüfung: gespeicherte Befundliste des Ordners sofort anzeigen, wenn sie zu den Grenzwerten passt.</summary>
        void OfferCached()
        {
            if (busy || cached == null || check == null || !check.CanScan) return;
            // Liste dieses Ordners ist schon da (gerade eingelesen oder bereits geladen)
            if (scan != null && !scanStale && string.Equals(scanRoot, check.Path, StringComparison.OrdinalIgnoreCase)) return;
            string when = cached.Time.ToString("g");
            Options want = ReadOptions();
            bool reeval = cached.Key != want.Key();
            if (reeval && (cached.Scan.Index == null || cached.Opt == null || LimitOptions(cached.Opt).Key() != want.Key()))
            {
                lblStatus.Text = L.F("Für diesen Ordner gibt es eine gespeicherte Befundliste vom {0}, aber mit anderen Grenzwerten oder Zielen – sie wird erst verwendet, wenn die Einstellungen wieder passen.", when);
                return;
            }
            UseCached(cached);
            if (reeval) ReevaluateNow(want);
            ShowRecs(scan.Recs, L.F("Gespeicherter Stand vom {0}", when) + " · " + ScanHeadline());
            lblStatus.Text = reeval
                ? L.F("Gespeicherte Befundliste vom {0} geladen und mit den aktuellen Grenzwerten neu bewertet – ohne neues Einlesen. Zum Aktualisieren „Einlesen & Auditieren“ ausführen.", when)
                : L.F("Gespeicherte Befundliste vom {0} geladen – ohne neues Einlesen. Zum Aktualisieren „Einlesen & Auditieren“ ausführen.", when);
        }

        /// <summary>Der Datenbestand wurde verändert: Liste im Speicher und auf der Platte gilt nicht mehr.</summary>
        void MarkStale(bool allRoots)
        {
            scanStale = true; scanCached = false; cached = null;
            if (allRoots) ScanCache.DropAll(); else ScanCache.Drop(scanRoot);
        }

        string ScanHeadline()
        {
            return L.F("Geprüft: {0} Dateien, {1} Ordner, {2} · {3} Befunde", scan.Files.ToString("N0"), scan.Dirs.ToString("N0"), Fmt.Size(scan.Bytes), scan.Recs.Count.ToString("N0"));
        }

        void AfterScan(Fn fn, Options opt)
        {
            List<Rec> recs = scan.Recs;
            string title = FnName(fn);
            switch (fn)
            {
                case Fn.Deep:
                case Fn.Toxic:
                    if (opt.Deep)
                    {
                        int n = recs.Count(r => r.Cat == C.Access);
                        Finish(fn, recs, ScanHeadline() + " · " + (n == 0 ? L.T("Keine Zugriffsprobleme: alle Ordner und Dateien sind vorhanden und bearbeitbar.") : L.F("{0} Zugriffsprobleme", n.ToString("N0"))));
                        if (n > 0) SelectSummary(C.Access);
                        break;
                    }
                    Finish(fn, recs, ScanHeadline());
                    break;
                case Fn.Delete:
                    {
                        bool zero = cbZero.Checked, perm = cbPermanent.Checked;
                        var items = recs.Where(r => r.Cat == C.Junk || (zero && r.Problem == P.Zero)).ToList();
                        if (items.Count == 0) { Finish(fn, new List<Rec>(), ScanHeadline() + " · " + L.T("Keinen Datenmüll gefunden.")); return; }
                        ShowRecs(items, L.F("{0} Elemente Datenmüll gefunden ({1}) – noch nichts geändert.", items.Count.ToString("N0"), Fmt.Size(items.Sum(r => r.Size))));
                        string qDir;
                        if (!GetQuar(opt.Root, !perm, out qDir)) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                        string msg = perm
                            ? L.F("{0} Elemente werden ENDGÜLTIG gelöscht. Das kann nicht rückgängig gemacht werden.", items.Count.ToString("N0"))
                            : L.F("{0} Elemente werden in den Quarantäne-Ordner verschoben:", items.Count.ToString("N0")) + "\r\n" + qDir + "\r\n\r\n" +
                              L.T("Von dort lassen sie sich über „Rückgängig…“ wiederherstellen.") + OtherDriveHint(opt.Root, qDir);
                        msg += "\r\n\r\n" + L.T("Fortfahren?");
                        string qRun = QuarTarget(qDir);
                        if (UiUtil.Box(this, msg, title, MessageBoxButtons.YesNo, perm ? MessageBoxIcon.Warning : MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                        { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                        List<Rec> res = null;
                        RunBg(perm ? "Lösche …" : "Verschiebe in Quarantäne …", delegate (Progress p) { res = Engine.ExecDelete(items, qRun, perm, p); }, delegate { FinishAction(fn, res); });
                        break;
                    }
                case Fn.Repair:
                case Fn.Paths:
                case Fn.Names:
                    {
                        List<Proposal> props = null;
                        AiNames ai = fn != Fn.Repair && cbAi.Checked ? new AiNames() : null;
                        Func<Progress, List<Proposal>> plan = delegate (Progress p)
                        {
                            // Abkürzungsliste zum Zeitpunkt der Planung – Änderungen wirken ohne Neustart
                            var abbr = Abbr.Active();
                            return fn == Fn.Repair ? Engine.PlanRepair(recs, p) : fn == Fn.Names ? Engine.PlanShortNames(recs, opt, abbr, p, ai) : Engine.PlanShortPaths(recs, opt, abbr, p, ai);
                        };
                        // Neuberechnung im Vorschlagsfenster nach einer neuen Abkürzung: vorhandene KI-Vorschläge gelten weiter, nie ein neuer Abruf
                        Func<List<Proposal>> replan = fn == Fn.Repair ? null : (Func<List<Proposal>>)delegate
                        {
                            if (ai != null) ai.Collecting = false;
                            return plan(new Progress());
                        };
                        RunBg("Erzeuge Vorschläge …", delegate (Progress p) { props = plan(p); }, delegate
                        {
                            if (progress.Cancel) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                            if (ai == null || ai.Pending.Count == 0) { ShowRenameProposals(fn, title, opt, props, ai, replan); return; }
                            int sent = ai.Pending.Count;
                            bool asked = Claude.AskFirst;
                            Action send = delegate
                            {
                                string err = null;
                                RunBg("Frage Claude nach Vorschlägen …", delegate (Progress p)
                                {
                                    err = Claude.Shorten(ai, L.Current, Abbr.Active(), p);
                                    ai.Collecting = false;
                                    if (!p.Cancel) { p.Text = L.T("Erzeuge Vorschläge …"); props = plan(p); }
                                }, delegate
                                {
                                    if (progress.Cancel) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                                    string note = null;
                                    if (err != null)
                                        UiUtil.Box(this, err + "\r\n\r\n" + L.T("Es werden die Vorschläge der Regeln verwendet."), title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                                    else if (!asked)
                                    {
                                        // ohne Rückfrage gesendet: steht im Hinweis des Vorschlagsfensters und bleibt auch nach „Abbrechen“ in der Statuszeile
                                        note = SentNote(sent);
                                        lblStatus.Text = note;
                                    }
                                    ShowRenameProposals(fn, title, opt, props, ai, replan, note);
                                });
                            };
                            // ohne Rückfrage (Einstellung unter dem Zahnrad): direkt senden, die Statuszeile nennt danach, was gesendet wurde
                            if (!asked) { send(); return; }
                            string ask = L.F("{0} Namen lassen sich mit den Regeln nur kürzen, indem sie abgeschnitten werden.", sent.ToString("N0")) + "\r\n\r\n" +
                                L.F("Für bessere Vorschläge werden diese Namen jetzt an Claude (Anthropic, Modell {0}) gesendet – nur die Namen, der Name des jeweiligen Ordners sowie die eingeschalteten Abkürzungen, keine Dateiinhalte und keine vollständigen Pfade.", Claude.Model) + "\r\n\r\n" +
                                L.T("Ja = an Claude senden · Nein = ohne KI weiter (Namen werden abgeschnitten)");
                            DialogResult dr = UiUtil.Box(this, ask, title, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                            if (dr == DialogResult.Cancel) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                            if (dr == DialogResult.No) { ai.Collecting = false; ShowRenameProposals(fn, title, opt, props, null, replan); return; }
                            send();
                        });
                        break;
                    }
                case Fn.Empty:
                    {
                        var items = recs.Where(r => r.Problem == P.EmptyDir).ToList();
                        if (items.Count == 0) { Finish(fn, new List<Rec>(), ScanHeadline() + " · " + L.T("Keine leeren Ordner gefunden.")); return; }
                        ShowRecs(items, L.F("{0} leere Ordner gefunden – noch nichts geändert.", items.Count.ToString("N0")));
                        bool perm = cbPermanent.Checked;
                        string qDir;
                        if (!GetQuar(opt.Root, !perm, out qDir)) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                        string msg = (perm ? L.F("{0} leere Ordner werden ENDGÜLTIG gelöscht.", items.Count.ToString("N0"))
                                           : L.F("{0} leere Ordner werden in den Quarantäne-Ordner verschoben:", items.Count.ToString("N0")) + "\r\n" + qDir) + "\r\n\r\n" +
                                     L.T("Werden übergeordnete Ordner dadurch leer, werden sie ebenfalls entfernt.") + "\r\n\r\n" + L.T("Fortfahren?");
                        if (UiUtil.Box(this, msg, title, MessageBoxButtons.YesNo, perm ? MessageBoxIcon.Warning : MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                        { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                        string qRun = QuarTarget(qDir);
                        List<Rec> res = null;
                        RunBg(perm ? "Lösche …" : "Verschiebe in Quarantäne …", delegate (Progress p) { res = Engine.ExecEmptyDirs(items, opt.Root, qRun, perm, p); }, delegate { FinishAction(fn, res); });
                        break;
                    }
                case Fn.Big:
                    {
                        var big = recs.Where(r => r.Problem == P.Big).ToList();
                        if (big.Count == 0) { Finish(fn, new List<Rec>(), ScanHeadline() + " · " + L.T("Keine übergroßen Dateien gefunden.")); return; }
                        ShowRecs(big, L.F("{0} übergroße Dateien gefunden ({1}) – noch nichts geändert.", big.Count.ToString("N0"), Fmt.Size(big.Sum(r => r.Size))));
                        bool perm = cbPermanent.Checked;
                        List<BigItem> items;
                        using (var f = new BigFileForm(big, perm))
                        {
                            if (f.ShowDialog(this) != DialogResult.OK) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                            items = f.Items;
                        }
                        string qDir;
                        if (!GetQuar(opt.Root, !perm && items.Any(x => x.Delete), out qDir)) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                        List<Rec> res = null;
                        string qRun = QuarTarget(qDir);
                        RunBg("Bearbeite übergroße Dateien …", delegate (Progress p) { res = Engine.ExecBig(items, qRun, perm, p); }, delegate { FinishAction(fn, res); });
                        break;
                    }
            }
        }

        /// <summary>Zeigt die Umbenennungsvorschläge (oder führt sie sofort aus) und benennt dann um.</summary>
        /// <param name="replan">Neuberechnung mit der aktuellen Abkürzungsliste (null = Fenster ohne „Abkürzung anlegen…“)</param>
        /// <param name="note">optional: Hinweis ganz vorn im Vorschlagsfenster und nach „Abbrechen“ in der Statuszeile (z. B. ohne Rückfrage an Claude gesendet)</param>
        void ShowRenameProposals(Fn fn, string title, Options opt, List<Proposal> props, AiNames ai, Func<List<Proposal>> replan, string note = null)
        {
            string cancelled = L.T("Abgebrochen – es wurde nichts geändert.") + (note == null ? "" : " · " + note);
                            if (props.Count == 0)
                            {
                                Finish(fn, new List<Rec>(), ScanHeadline() + " · " + (fn == Fn.Repair ? L.T("Keine reparaturbedürftigen Namen gefunden.") : fn == Fn.Names ? L.T("Keine überlangen Dateinamen gefunden.") : L.T("Keine überlangen Pfade gefunden.")));
                                return;
                            }
                            int doable = props.Count(x => x.Checked);
                            if (cbImmediate.Checked)
                            {
                                if (doable == 0 || UiUtil.Box(this, L.F("{0} Umbenennungen werden ohne Einzelprüfung sofort ausgeführt.", doable.ToString("N0")) + "\r\n\r\n" + L.T("Fortfahren?"), title,
                                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                                {
                                    if (doable == 0) FinishAction(fn, Engine.ExecRenames(props, new Progress()));
                                    else lblStatus.Text = cancelled;
                                    return;
                                }
                            }
                            else
                            {
                                using (var f = new ProposalForm(title + " – " + L.T("Vorschläge prüfen"),
                                    RenameHint(props, "Achtung: Verknüpfungen auf umbenannte Dateien (z. B. in Excel-Formeln oder Verknüpfungsdateien) zeigen danach ins Leere.", note), props))
                                {
                                    f.Replan = replan;
                                    f.MaxName = (int)numName.Value;
                                    f.HintText = delegate { return RenameHint(props, "Achtung: Verknüpfungen auf umbenannte Dateien (z. B. in Excel-Formeln oder Verknüpfungsdateien) zeigen danach ins Leere.", note); };
                                    if (f.ShowDialog(this) != DialogResult.OK) { lblStatus.Text = cancelled; return; }
                                }
                            }
                            List<Rec> res = null;
                            string qRef;
                            if (!RefQuar(opt.Root, out qRef)) return;
                            RunBg("Benenne um …", delegate (Progress p) { res = RenameWithRefs(props, opt, qRef, p); }, delegate { FinishAction(fn, res); });
        }

        // ---------- Verweise beim Umbenennen ----------
        /// <summary>Quarantäne für die Sicherung geänderter Dokumente – nur nötig, wenn „Verweise mit anpassen“ an ist. qRun = null: aus.</summary>
        bool RefQuar(string root, out string qRun)
        {
            qRun = null;
            if (!cbRefs.Checked) return true;
            string q;
            if (!GetQuar(root, true, out q)) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return false; }
            qRun = QuarTarget(q);
            return true;
        }

        static List<Rec> RenameWithRefs(List<Proposal> props, Options opt, string qRef, Progress p)
        {
            List<Rec> res = Engine.ExecRenames(props, p);
            if (qRef != null && !p.Cancel) res.AddRange(Engine.UpdateRefsAfterRename(opt, res, qRef, p));
            return res;
        }

        // ---------- Prüfungen des Dateiinhalts ----------
        /// <summary>Funktionen, die alle Dateien brauchen: Ordner einlesen (mit Dateiliste), dann die eigentliche Prüfung – beides im Hintergrund.</summary>
        void StartContent(Fn fn, Options opt)
        {
            bool online = cbOnline.Checked;
            string manifest = null, manifestOut = null;
            if (fn == Fn.Verify)
            {
                using (var d = new OpenFileDialog())
                {
                    d.Title = L.T("Prüfsummenliste wählen");
                    d.Filter = L.T("Prüfsummenlisten") + " (*.sha256)|*.sha256|" + L.T("Alle Dateien") + "|*.*";
                    d.InitialDirectory = CsvDir();
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    manifest = d.FileName;
                }
            }
            if (fn == Fn.Manifest)
            {
                string safe = new string(Native.NameOf(opt.Root).Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c).ToArray()).Trim('_');
                if (safe.Length == 0) safe = "Laufwerk";
                manifestOut = Path.Combine(CsvDir(), "ArchiveManager-Pruefsummen-" + safe + "-" + DateTime.Now.ToString("yyMMdd-HHmm") + ".sha256");
            }
            Scanner sc = null;
            DateTime when = DateTime.Now;
            var problems = new List<Rec>();
            List<DupGroup> groups = null;
            List<RefInfo> refs = null;
            List<Rec> found = null;
            int skipped = 0, count = 0, listed = 0;
            long bytes = 0;
            RunBg(L.F("Durchsuche {0} …", opt.Root), delegate (Progress p)
            {
                sc = new Scanner(opt, p) { Collect = true };
                sc.Run();
                if (p.Cancel) return;
                when = DateTime.Now;
                ScanCache.Save(sc, opt, when);
                List<FileItem> files = sc.AllFiles;
                switch (fn)
                {
                    case Fn.Dups: groups = Engine.FindDuplicates(files, online, p, problems); break;
                    case Fn.Refs: refs = Engine.FindRefs(files, online, p, problems); break;
                    case Fn.Content: found = Engine.CheckContent(files, online, p, out skipped); break;
                    case Fn.Manifest: found = Engine.WriteManifest(files, opt.Root, manifestOut, online, p, out count, out bytes); break;
                    case Fn.Verify: found = Engine.VerifyManifest(files, opt.Root, manifest, online, p, out count, out listed); break;
                }
            }, delegate
            {
                if (sc != null && sc.Recs != null && sc.Duration > TimeSpan.Zero)
                {
                    scan = sc; scanKey = opt.Key(); scanRoot = opt.Root; scanStale = false; scanDeep = false;
                    scanTime = when; scanCached = false; cached = null; scanOpt = opt;
                    if (!Settings.ReadOnly) { Settings.Set("LetzterOrdner", opt.Root); AddHistory(txtPath, PathHistKey, opt.Root); if (opt.PrefixLen > 0) AddHistory(txtPrefix, PrefixHistKey, txtPrefix.Text); }
                }
                if (progress.Cancel) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                int online0 = sc.AllFiles.Count(f => f.Online);
                string onlineNote = online || online0 == 0 ? "" : " · " + L.F("{0} nur online vorhandene Dateien nicht gelesen", online0.ToString("N0"));
                switch (fn)
                {
                    case Fn.Content:
                        Finish(fn, found, L.F("Dateiinhalte geprüft: {0} Dateien · {1} Auffälligkeiten", sc.AllFiles.Count.ToString("N0"), found.Count.ToString("N0")) + onlineNote);
                        break;
                    case Fn.Manifest:
                        Finish(fn, found, L.F("Prüfsummenliste erstellt: {0} Dateien ({1})", count.ToString("N0"), Fmt.Size(bytes)) + onlineNote);
                        SetStatusFile(L.F("Prüfsummenliste gespeichert: {0}", Path.GetFileName(manifestOut)), manifestOut);
                        UiUtil.Box(this, L.F("Die Prüfsummenliste wurde gespeichert:\r\n{0}", manifestOut) + "\r\n\r\n" +
                            L.T("Bewahren Sie sie zusammen mit dem Archiv auf. Später prüft die Funktion „Prüfe gegen Prüfsummenliste“ – oder z. B. 7-Zip bzw. sha256sum – ob alles vollständig und unverändert angekommen ist.") +
                            (found.Count > 0 ? "\r\n\r\n" + L.F("{0} Dateien konnten nicht aufgenommen werden – sie stehen in der Liste.", found.Count.ToString("N0")) : ""),
                            FnName(fn), MessageBoxButtons.OK, found.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                        break;
                    case Fn.Verify:
                        {
                            int miss = found.Count(r => r.Problem == P.SumMissing), chg = found.Count(r => r.Problem == P.SumChanged), extra = found.Count(r => r.Problem == P.SumExtra);
                            Finish(fn, found, L.F("Abgleich mit {0}: {1} von {2} Dateien unverändert · {3} fehlen · {4} abweichend · {5} nicht in der Liste",
                                Path.GetFileName(manifest), count.ToString("N0"), listed.ToString("N0"), miss.ToString("N0"), chg.ToString("N0"), extra.ToString("N0")) + onlineNote);
                            break;
                        }
                    case Fn.Dups: ShowDups(groups, problems, opt, onlineNote); break;
                    case Fn.Refs: ShowRefs(refs, problems, opt, onlineNote); break;
                }
            });
        }

        void ShowDups(List<DupGroup> groups, List<Rec> problems, Options opt, string note)
        {
            Fn fn = Fn.Dups;
            long waste = groups.Sum(g => g.Size * (g.Files.Count - 1));
            int extra = groups.Sum(g => g.Files.Count - 1);
            var recs = Engine.DupRecs(groups).Concat(problems).ToList();
            Finish(fn, recs, L.F("{0} Gruppen inhaltlich gleicher Dateien · {1} überzählige Kopien · {2} könnten frei werden", groups.Count.ToString("N0"), extra.ToString("N0"), Fmt.Size(waste)) + note);
            if (groups.Count == 0 || ShotFile != null) return;
            bool perm = cbPermanent.Checked;
            List<FileItem> remove;
            using (var f = new DupForm(groups, perm))
            {
                if (f.ShowDialog(this) != DialogResult.OK) { lblStatus.Text = L.T("Es wurde nichts geändert. Die Liste der Duplikate steht in der Ergebnisdatei."); return; }
                remove = f.Remove;
            }
            string qDir;
            if (!GetQuar(opt.Root, !perm, out qDir)) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
            string msg = (perm ? L.F("{0} Dateien werden ENDGÜLTIG gelöscht. Das kann nicht rückgängig gemacht werden.", remove.Count.ToString("N0"))
                               : L.F("{0} Dateien werden in den Quarantäne-Ordner verschoben:", remove.Count.ToString("N0")) + "\r\n" + qDir + "\r\n\r\n" + L.T("Von dort lassen sie sich über „Rückgängig…“ wiederherstellen.") + OtherDriveHint(opt.Root, qDir)) +
                         "\r\n\r\n" + L.T("Achtung: Verknüpfungen und Hyperlinks, die auf eine entfernte Kopie zeigen, funktionieren danach nicht mehr – im Zweifel vorher „Prüfe Verweise auf Dateien“ ausführen.") +
                         "\r\n\r\n" + L.T("Fortfahren?");
            if (UiUtil.Box(this, msg, FnName(fn), MessageBoxButtons.YesNo, perm ? MessageBoxIcon.Warning : MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
            var items = remove.Select(x => Engine.FileRec(C.Dup, P.Same, x, "")).ToList();
            string qRun = QuarTarget(qDir);
            List<Rec> res = null;
            RunBg(perm ? "Lösche …" : "Verschiebe in Quarantäne …", delegate (Progress p) { res = Engine.ExecDelete(items, qRun, perm, p); }, delegate { FinishAction(fn, res); });
        }

        void ShowRefs(List<RefInfo> refs, List<Rec> problems, Options opt, string note)
        {
            Fn fn = Fn.Refs;
            var recs = Engine.RefRecs(refs, opt.Root).Concat(problems).ToList();
            int broken = refs.Count(r => !r.Exists);
            Finish(fn, recs, L.F("{0} Verweise in {1} Dokumenten · {2} zeigen ins Leere", refs.Count.ToString("N0"), refs.Select(r => r.Doc).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString("N0"), broken.ToString("N0")) + note);
            if (broken == 0 || ShotFile != null) return;
            List<Proposal> props = Engine.PlanRefFixes(refs, scan.AllFiles);
            if (props.Count == 0) return;
            if (UiUtil.Box(this, L.F("{0} Verweise zeigen ins Leere. Für {1} davon liegt im Ordner genau eine Datei mit demselben Namen – vermutlich wurde sie verschoben.", broken.ToString("N0"), props.Count.ToString("N0")) +
                "\r\n\r\n" + L.T("Vorschläge zum Anpassen der Verweise anzeigen?"), FnName(fn), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            string hint = L.T("Markierte Verweise werden im jeweiligen Dokument auf das neue Ziel umgestellt. Das neue Ziel können Sie in der gelben Spalte ändern.") + " " +
                L.T("Jedes geänderte Dokument wird vorher unverändert in den Quarantäne-Ordner gesichert und lässt sich über „Rückgängig…“ wiederherstellen.");
            using (var f = new ProposalForm(FnName(fn) + " – " + L.T("Vorschläge prüfen"), hint, props,
                new[] { "Ausführen", "Bisheriges Ziel", "Neues Ziel (änderbar)", "Art", "Dokument" }, true))
            {
                if (f.ShowDialog(this) != DialogResult.OK) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
            }
            string qDir;
            if (!GetQuar(opt.Root, true, out qDir)) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
            string qRun = QuarTarget(qDir);
            List<Rec> res = null;
            RunBg("Passe Verweise an …", delegate (Progress p) { res = Engine.ExecRefFixes(props, qRun, p); }, delegate { FinishAction(fn, res); });
        }

        void StartUndo()
        {
            if (busy || BackupBlocks()) return;
            string file;
            using (var d = new OpenFileDialog())
            {
                d.Title = L.T("Ergebnisdatei des Laufs wählen, der zurückgenommen werden soll");
                d.Filter = L.T("Ergebnisdateien") + " (ArchiveManager-Ergebnis-*.csv)|ArchiveManager-Ergebnis-*.csv;Archivschleuse-Ergebnis-*.csv;toxic-File-Check-Result-*.csv|" + L.T("Alle CSV-Dateien") + "|*.csv";
                d.InitialDirectory = lastCsv != null ? Path.GetDirectoryName(lastCsv) : CsvDir();
                if (lastCsv != null) d.FileName = Path.GetFileName(lastCsv);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                file = d.FileName;
            }
            if (UiUtil.Box(this, L.F("Alle erfolgreichen Umbenennungen, Verschiebungen und Quarantäne-Vorgänge aus\r\n{0}\r\nwerden zurückgenommen. Endgültig gelöschte Dateien können nicht wiederhergestellt werden.", Path.GetFileName(file)) +
                "\r\n\r\n" + L.T("Fortfahren?"), "Rückgängig",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            List<Rec> res = null;
            string qUndo = QuarDir();
            RunBg("Mache rückgängig …", delegate (Progress p) { res = Engine.Undo(file, qUndo, p); }, delegate
            {
                MarkStale(true);
                if (res.Count == 0) { lblStatus.Text = L.T("In dieser Datei gibt es nichts, was zurückgenommen werden kann."); UiUtil.Box(this, lblStatus.Text, "Rückgängig", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                WriteAndShow(L.T("Rückgängig"), res, ResultHeadline(L.T("Rückgängig"), res));
            });
        }

        static string ResultHeadline(string title, List<Rec> res)
        {
            int ok = res.Count(r => r.Cat == C.ResOk), err = res.Count(r => r.Cat == C.ResErr), skip = res.Count(r => r.Cat == C.ResSkip);
            return title + ": " + L.F("{0} erfolgreich, {1} Fehler, {2} übersprungen", ok.ToString("N0"), err.ToString("N0"), skip.ToString("N0"));
        }

        void FinishAction(Fn fn, List<Rec> res)
        {
            WriteAndShow(FnName(fn), res, ResultHeadline(FnName(fn), res));
            UpdateScan(res);
        }

        void Finish(Fn fn, List<Rec> recs, string headline)
        {
            WriteAndShow(FnName(fn), recs, headline);
        }

        void WriteAndShow(string function, List<Rec> recs, string headline)
        {
            string csv = null;
            try { csv = Csv.Write(function, recs, CsvDir(), null); lastCsv = csv; }
            catch (Exception ex) { UiUtil.Box(this, L.T("Die CSV-Datei konnte nicht geschrieben werden:") + "\r\n" + ex.Message, "CSV", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            ShowRecs(recs, headline);
            if (csv != null) SetStatusFile(L.T("Fertig.") + " " + L.F("Ergebnis gespeichert: {0}", Path.GetFileName(csv)), csv);
            else lblStatus.Text = L.T("Fertig.");
            if (ShotFile != null)
            {
                var t = new System.Windows.Forms.Timer();
                t.Interval = 700;
                t.Tick += delegate
                {
                    t.Stop();
                    if (ShotDialog != null && ShotDialog.EndsWith("+max"))
                    {
                        // Testmodus …+max: vorher maximieren (Bildschirmbreite wie im Alltag)
                        ShotDialog = ShotDialog.Substring(0, ShotDialog.Length - 4);
                        if (ShotDialog.Length == 0) ShotDialog = null;
                        WindowState = FormWindowState.Maximized;
                        Application.DoEvents();
                    }
                    if (ShotDialog != null && ShotDialog.StartsWith("fn:"))
                    {
                        // Testmodus: Funktion vorwählen (fn:Paths, fn:Delete+perm, fn:Names+quick …) und das Hauptfenster fotografieren
                        string[] parts = ShotDialog.Substring(3).Split('+');
                        fnShowAll = true; BuildFnList();
                        foreach (object o in cmbFn.Items) { var fi = (FnItem)o; if ((fi.Fn != null && fi.Fn.Value.ToString() == parts[0]) || (fi.Undo && parts[0] == "Undo")) cmbFn.SelectedItem = fi; }
                        if (parts.Contains("perm")) cbPermanent.Checked = true;
                        if (parts.Contains("now")) cbImmediate.Checked = true;
                        if (parts.Contains("manual")) numPath.Value = 300;
                        if (parts.Contains("win")) cbWin.Checked = true;
                        if (parts.Contains("quick"))
                            foreach (DataGridViewRow row in gridSum.Rows) { var tg = row.Tag as string[]; if (tg != null && tg[1] == P.LongName) { row.Selected = true; break; } }
                        Application.DoEvents();
                        SaveShot(this, ShotFile);
                    }
                    else if (ShotDialog != null && ShotDialog.StartsWith("reeval:"))
                    {
                        // Testmodus: reeval:<Max. Dateiname>[+filter] – Grenzwert nach dem Einlesen ändern und die neu bewertete Liste fotografieren
                        string[] parts = ShotDialog.Substring(7).Split('+');
                        if (parts.Contains("filter")) view.SetFilter(C.Struct, P.LongName);
                        numName.Value = int.Parse(parts[0]);
                        var t4 = new System.Windows.Forms.Timer();
                        t4.Interval = 2000;
                        t4.Tick += delegate { t4.Stop(); SaveShot(this, ShotFile); Close(); };
                        t4.Start();
                        return;
                    }
                    else if (ShotDialog == "status")
                    {
                        // Testmodus: nur die Statuszeile zeichnen (im Bild des ganzen Fensters ist sie abgeschnitten)
                        Control row = lblStatus.Parent;
                        using (var bmp = new Bitmap(row.Width, row.Height))
                        {
                            row.DrawToBitmap(bmp, new Rectangle(Point.Empty, row.Size));
                            bmp.Save(ShotFile, System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    else if (ShotDialog == "filter")
                    {
                        // Testmodus: zwei Probleme anhaken, Liste aufklappen und den Bildschirm abfotografieren (DrawToBitmap zeigt die Liste nicht)
                        view.TestMultiFilter();
                        var t3 = new System.Windows.Forms.Timer();
                        t3.Interval = 600;
                        t3.Tick += delegate
                        {
                            t3.Stop();
                            Rectangle b = Bounds;
                            using (var bmp = new Bitmap(b.Width, b.Height))
                            {
                                using (Graphics g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                                bmp.Save(ShotFile, System.Drawing.Imaging.ImageFormat.Png);
                            }
                            Close();
                        };
                        t3.Start();
                        return;
                    }
                    else if (ShotDialog == "critcancel")
                    {
                        // Testmodus: Kriterien aufklappen, Max. Dateiname und Archivziel ändern, nach der Neubewertung „Abbrechen“ – danach muss alles wie vorher sein
                        OpenCrit(false);
                        numName.Value = 30; cbFat.Checked = true;
                        var t5 = new System.Windows.Forms.Timer();
                        t5.Interval = 2000;
                        int step = 0;
                        t5.Tick += delegate
                        {
                            if (step++ == 0) { CloseCrit(true); return; }
                            t5.Stop(); SaveShot(this, ShotFile); Close();
                        };
                        t5.Start();
                        return;
                    }
                    else if (ShotDialog == "checks")
                    {
                        // Testmodus: Kästchen per Mausnachricht anklicken (Zeile 0, Zeile 2, Umschalt+Zeile 4, dann Überschrift zweimal) und protokollieren
                        var log = new System.Text.StringBuilder();
                        view.TestClickBox(0, false); log.AppendLine("Zeile 0: " + view.SelectedCount);
                        view.TestClickBox(2, false); log.AppendLine("Zeile 2: " + view.SelectedCount);
                        view.TestClickBox(4, true); log.AppendLine("Umschalt Zeile 4: " + view.SelectedCount);
                        view.TestClickBox(2, false); log.AppendLine("Zeile 2 ab: " + view.SelectedCount);
                        view.TestClickBox(-1, false); log.AppendLine("Überschrift: " + view.SelectedCount);
                        view.TestClickBox(-1, false); log.AppendLine("Überschrift erneut: " + view.SelectedCount);
                        view.TestClickBox(1, false); view.TestClickBox(3, false); log.AppendLine("Zeilen 1 und 3: " + view.SelectedCount);
                        File.WriteAllText(ShotFile + ".txt", log.ToString());
                        Application.DoEvents();
                        SaveShot(this, ShotFile);
                    }
                    else if (ShotDialog == "frame")
                    {
                        // Testmodus: Titelleiste – Trefferflächen, Maximieren, Wiederherstellen
                        var log = new System.Text.StringBuilder();
                        Func<Point, int> hit = pt => { Point s = PointToScreen(pt); return (int)SendMessage(Handle, 0x0084, IntPtr.Zero, (IntPtr)((s.Y << 16) | (s.X & 0xFFFF))); };
                        Rectangle mx = RectangleToClient(Caption.RectangleToScreen(Caption.BtnMax.Bounds));
                        log.AppendLine("Titel Mitte: " + hit(new Point(ClientSize.Width / 3, Caption.Height / 2)) + " (2 = Titelleiste)");
                        log.AppendLine("Maximieren: " + hit(new Point(mx.Left + mx.Width / 2, mx.Top + mx.Height / 2)) + " (9 = Maximieren-Knopf)");
                        log.AppendLine("Oberer Rand: " + hit(new Point(ClientSize.Width / 2, 1)) + " (12 = Größe oben)");
                        log.AppendLine("Inhalt: " + hit(new Point(ClientSize.Width / 2, Caption.Height + 40)) + " (1 = Innenbereich)");
                        log.AppendLine("Leiste selbst: " + (int)SendMessage(Caption.Handle, 0x0084, IntPtr.Zero, IntPtr.Zero) + ", Maximieren-Knopf selbst: " + (int)SendMessage(Caption.BtnMax.Handle, 0x0084, IntPtr.Zero, IntPtr.Zero) + " (-1 = durchlässig)");
                        log.AppendLine("Fenster " + Bounds + ", Inhalt oben am Bildschirm " + PointToScreen(Point.Empty).Y + ", Leiste " + Caption.Bounds);
                        ToggleMaximize(); Application.DoEvents();
                        Rectangle wa = Screen.FromControl(this).WorkingArea;
                        log.AppendLine("Maximiert: Inhalt oben " + PointToScreen(Point.Empty).Y + " / Arbeitsbereich oben " + wa.Top + ", Inhalt unten " + PointToScreen(new Point(0, ClientSize.Height)).Y + " / " + wa.Bottom + ", Knopf: " + (Caption.BtnMax.Glyph == CaptionButton.Restore ? "Wiederherstellen" : "Maximieren"));
                        SaveShot(this, Path.ChangeExtension(ShotFile, null) + "_max.png");
                        ToggleMaximize(); Application.DoEvents();
                        log.AppendLine("Wiederhergestellt: " + Bounds + ", Knopf: " + (Caption.BtnMax.Glyph == CaptionButton.Restore ? "Wiederherstellen" : "Maximieren"));
                        File.WriteAllText(ShotFile + ".txt", log.ToString());
                        SaveShot(this, ShotFile);
                    }
                    else if (ShotDialog == "crit" || ShotDialog == "critedit")
                    {
                        // Testmodus: Audit-Kriterien aufgeklappt (über „Audit“ bzw. über „Ändern…“)
                        OpenCrit(ShotDialog == "crit");
                        Application.DoEvents();
                        SaveShot(this, ShotFile);
                    }
                    else if (ShotDialog != null && ShotDialog.StartsWith("proposals"))
                    {
                        // Testmodus: proposals[:<Max. Dateiname>][+abbr|+omit] – Vorschlagsfenster „Ändere überlange Dateinamen“ mit allen Herkunftsarten.
                        // Der KI-Vorschlag ist nur simuliert (kein Abruf); „Von Hand“ entsteht über die echte Bearbeitung der Zelle.
                        // +abbr / +omit: danach Filter setzen und eine Abkürzung bzw. ein Wort zum Weglassen anlegen – die Neuberechnung muss alle Zeilen erfassen.
                        string[] pparts = ShotDialog.Split('+');
                        if (pparts[0].Length > 10) numName.Value = int.Parse(pparts[0].Substring(10));
                        Options o = LimitOptions(scanOpt);
                        List<Rec> recs = Scanner.Reevaluate(scan.Recs, scan.Index, o);
                        var abbr = Abbr.Active();
                        var ai = new AiNames();
                        Engine.PlanShortNames(recs, o, abbr, new Progress(), ai);
                        ai.Collecting = false;
                        AiNames.Item it = ai.Pending.FirstOrDefault(x => x.Name.StartsWith("Protokoll")) ?? ai.Pending.FirstOrDefault();
                        if (it != null)
                        {
                            string fake = string.Join(" ", it.Name.Split(' ').Where(w => w.Length > 0).Select(w => w.Length > 5 ? w.Substring(0, 5) : w));
                            ai.Set(it.Id, fake.Length > it.Max ? fake.Substring(0, it.Max).TrimEnd() : fake, "Test – simulierter KI-Vorschlag ohne Abruf");
                        }
                        List<Proposal> props = Engine.PlanShortNames(recs, o, abbr, new Progress(), ai);
                        var d = new ProposalForm(FnName(Fn.Names) + " – " + L.T("Vorschläge prüfen"),
                            RenameHint(props, "Achtung: Verknüpfungen auf umbenannte Dateien (z. B. in Excel-Formeln oder Verknüpfungsdateien) zeigen danach ins Leere."), props);
                        d.Replan = delegate { return Engine.PlanShortNames(recs, o, Abbr.Active(), new Progress(), ai); };
                        d.MaxName = (int)numName.Value;
                        d.HintText = delegate { return RenameHint(props, "Achtung: Verknüpfungen auf umbenannte Dateien (z. B. in Excel-Formeln oder Verknüpfungsdateien) zeigen danach ins Leere."); };
                        d.Shown += delegate
                        {
                            int row = props.FindLastIndex(x => x.Origin == Origin.Cut);
                            if (row >= 0) d.TestEdit(row, "Von Hand gekürzt.txt");
                            if (pparts.Contains(@"dlg"))
                            {
                                // +dlg: nur das Fenster „Abkürzung anlegen“ für die Protokoll-Zeile fotografieren
                                Proposal pr = props.FirstOrDefault(x => x.OldName.StartsWith(@"Protokoll")) ?? props[0];
                                var a = new AbbrAddForm(pr, props);
                                a.Shown += delegate
                                {
                                    var t3 = new System.Windows.Forms.Timer();
                                    t3.Interval = 500;
                                    t3.Tick += delegate { t3.Stop(); SaveShot(a, ShotFile); a.Close(); };
                                    t3.Start();
                                };
                                a.ShowDialog(d);
                                a.Dispose();
                                d.Close();
                                return;
                            }
                            if (pparts.Contains(@"abbr") || pparts.Contains(@"omit"))
                            {
                                d.TestFilter(@"Sehr langer");
                                if (pparts.Contains(@"abbr")) d.TestAddAbbr(@"Lagerverwaltung", @"LV");
                                else d.TestAddAbbr(@"Abteilungsbesprechung", @"");
                            }
                            File.WriteAllLines(ShotFile + ".txt", props.Select(x => x.OldName + "\t" + x.NewName + "\t" + x.OriginText() + "\t" + x.OriginDetail().Replace("\n", " | ")));
                            var t2 = new System.Windows.Forms.Timer();
                            t2.Interval = 500;
                            t2.Tick += delegate { t2.Stop(); SaveShot(d, ShotFile); d.Close(); };
                            t2.Start();
                        };
                        d.ShowDialog(this);
                        d.Dispose();
                    }
                    else if (ShotDialog == @"abbr" || ShotDialog == @"abbr-try")
                    {
                        // Testmodus: Fenster „Abkürzungen“ fotografieren; abbr-try probiert vorher einen Namen aus und schreibt das Ergebnis nach <png>.txt
                        var d = new AbbrForm((int)numName.Value);
                        d.Shown += delegate
                        {
                            if (ShotDialog == @"abbr-try")
                            {
                                d.TestTry(@"Zusammenfassung der Besprechung mit der Geschäftsführung", 20);
                                File.WriteAllText(ShotFile + @".txt", d.Dump());
                            }
                            var t2 = new System.Windows.Forms.Timer();
                            t2.Interval = 500;
                            t2.Tick += delegate { t2.Stop(); SaveShot(d, ShotFile); d.Close(); };
                            t2.Start();
                        };
                        d.ShowDialog(this);
                        d.Dispose();
                    }
                    else if (ShotDialog == @"abbr-ideas" || ShotDialog == @"abbr-folders")
                    {
                        // Testmodus: Registerkarte „Ideen“ (bzw. „Gezählte Ordner…“) fotografieren; die ersten 10 Ideen nach <png>.txt
                        var d = new AbbrForm((int)numName.Value);
                        d.Shown += delegate
                        {
                            d.ShowIdeas();
                            File.WriteAllText(ShotFile + @".txt", d.DumpIdeas(10));
                            if (ShotDialog == @"abbr-folders")
                            {
                                var cf = new CountedFoldersForm();
                                cf.Shown += delegate
                                {
                                    var t3 = new System.Windows.Forms.Timer();
                                    t3.Interval = 500;
                                    t3.Tick += delegate { t3.Stop(); SaveShot(cf, ShotFile); cf.Close(); };
                                    t3.Start();
                                };
                                cf.ShowDialog(d);
                                cf.Dispose();
                                d.Close();
                                return;
                            }
                            var t2 = new System.Windows.Forms.Timer();
                            t2.Interval = 700;
                            t2.Tick += delegate { t2.Stop(); SaveShot(d, ShotFile); d.Close(); };
                            t2.Start();
                        };
                        d.ShowDialog(this);
                        d.Dispose();
                    }
                    else if (ShotDialog != null && (ShotDialog == @"sichern" || ShotDialog.StartsWith(@"sichern:")))
                    {
                        // Testmodi des Bereichs „Sichern“ (nur mit data=<Testordner>, siehe Program): schließen selbst
                        ShotBackup(ShotDialog);
                        return;
                    }
                    else if (ShotDialog != null && (ShotDialog == @"ziel" || ShotDialog.StartsWith(@"ziel:") || ShotDialog == @"konten" || ShotDialog == @"auftrag" || ShotDialog == @"auftrag:neu"))
                    {
                        // Testmodus (nur mit data=<Testordner>, siehe Program): Zielassistent (ziel, ziel:ort|konto|ordner|ablage|test|name),
                        // Anmeldefenster im Wartezustand bzw. mit Frage (ziel:login, ziel:frage) – ohne rclone-Aufruf –, Verbundene Konten
                        Form d = ShotDialog == @"konten" ? new AccountsForm()
                            : ShotDialog.StartsWith(@"auftrag") ? JobForm.ForShot(ShotDialog) : TargetWizard.ForShot(ShotDialog);
                        d.Shown += delegate
                        {
                            var t2 = new System.Windows.Forms.Timer();
                            t2.Interval = 700;
                            t2.Tick += delegate { t2.Stop(); SaveDialogShot(d, ShotFile); d.Close(); };
                            t2.Start();
                        };
                        d.ShowDialog(this);
                        d.Dispose();
                    }
                    else if (ShotDialog != null)
                    {
                        CheckBox[] tb = TargetBoxes();
                        Form d = ShotDialog == "info" ? (Form)new InfoForm()
                            : ShotDialog == "targets" ? (Form)new TargetInfoForm(tb.Select(c => c.Checked).ToArray(), tb.Select(c => c.Text).ToArray())
                            : new SettingsForm(exeDir);
                        d.Shown += delegate
                        {
                            var t2 = new System.Windows.Forms.Timer();
                            t2.Interval = 500;
                            t2.Tick += delegate { t2.Stop(); SaveShot(d, ShotFile); d.Close(); };
                            t2.Start();
                        };
                        d.ShowDialog(this);
                        d.Dispose();
                    }
                    else SaveShot(this, ShotFile);
                    Close();
                };
                t.Start();
            }
        }

        // ---------- Testmodi des Bereichs „Sichern“ ----------

        /// <summary>
        /// Testmodi des Bereichs „Sichern“, nur mit data=&lt;Testordner&gt; (Program.IsBackupShot):
        ///   sichern           – Liste mit allen Zuständen aus dem vorbereiteten Verlauf. Damit auch „wartet“ zu sehen ist, hält der
        ///                       Testmodus die Benutzersperre (wie ein anderer Prozess) und reiht Probeläufe des letzten Auftrags
        ///                       mit mehreren Zielen ein; danach wird alles wieder abgebrochen (ohne Verlaufszeile).
        ///   sichern:probelauf – echter Probelauf des ersten Auftrags mit nur lokalen, vorhandenen Zielen; fotografiert das Fenster.
        ///   sichern:protokoll – öffnet das neueste Protokoll im Verlauf des ersten Ziels, das eines hat.
        ///   sichern:lauf      – Lauf über die Oberfläche mit diesem Auftrag: Probelauf, „Jetzt sichern“ mit „Abbrechen“ in der
        ///                       Statuszeile beim Übertragen, „Jetzt sichern“ (setzt fort), „Abgleichlauf“. Ergebnisse nach
        ///                       &lt;png&gt;.txt; Fotos &lt;png&gt; (am Ende) sowie …_probe.png, …_abgebrochen.png, …_laeuft.png.
        /// </summary>
        void ShotBackup(string mode)
        {
            ShowView(true, false);
            string stem = Path.ChangeExtension(ShotFile, null);
            Action<int, Action> after = (ms, a) =>
            {
                var tm = new System.Windows.Forms.Timer { Interval = ms };
                tm.Tick += delegate { tm.Stop(); tm.Dispose(); a(); };
                tm.Start();
            };
            Action finish = null;
            finish = delegate
            {
                if (IsDisposed) return;
                if (backupQueue.Busy) { backupQueue.CancelAll(); after(300, finish); return; }
                Close();
            };
            BackupJob local = backupView.TestJobs.FirstOrDefault(j => j.Targets.Count > 0 && j.Targets.All(x => x.Kind == TargetKind.Local && Directory.Exists(x.Path)));
            switch (mode)
            {
                case @"sichern":
                    {
                        IDisposable held = null;
                        try { held = RunLock.TryAcquire(); } catch (Exception) { }
                        // letzter Auftrag mit mehreren Zielen: für sein erstes Ziel Probelauf und Lauf einreihen (wartet auf die
                        // Sperre bzw. wartet), die übrigen Ziele behalten ihren Zustand
                        BackupJob waiting = backupView.TestJobs.LastOrDefault(j => j.Targets.Count > 1);
                        if (waiting != null && backupView.TestSelect(waiting.Name, waiting.Targets[0].Name))
                        {
                            backupView.TestRun(RunKind.DryRun);
                            backupView.TestRun(RunKind.Regular);
                        }
                        // ein Ziel mit Verlauf wählen (am liebsten eines mit Anmeldefehler), damit unten der Verlauf zu sehen ist
                        var withHistory = backupView.TestJobs.SelectMany(j => j.Targets.Select(x => new { j, x, h = RunHistory.Read(j.Id, x.Id) }))
                            .Where(a => a.h.Count > 1).ToList();
                        var pickT = withHistory.FirstOrDefault(a => a.h[a.h.Count - 1].Result == RunResult.AuthExpired) ?? withHistory.FirstOrDefault();
                        if (pickT != null) backupView.TestSelect(pickT.j.Name, pickT.x.Name);
                        after(1500, delegate
                        {
                            SaveShot(this, ShotFile);
                            backupQueue.CancelAll();
                            after(500, delegate { if (held != null) held.Dispose(); finish(); });
                        });
                        return;
                    }
                case @"sichern:probelauf":
                    if (local == null) { File.WriteAllText(ShotFile + @".txt", @"kein Auftrag mit nur lokalen, vorhandenen Zielen"); finish(); return; }
                    backupView.WindowOpened += f => { if (f is ProbeForm) after(800, delegate { SaveDialogShot(f, ShotFile); f.Close(); finish(); }); };
                    backupView.TestSelect(local.Name, null);
                    backupView.TestRun(RunKind.DryRun);
                    return;
                case @"sichern:protokoll":
                    backupView.WindowOpened += f => { if (f is LogForm) after(700, delegate { SaveDialogShot(f, ShotFile); f.Close(); finish(); }); };
                    foreach (var j in backupView.TestJobs)
                        foreach (var tg in j.Targets)
                            if (RunHistory.Read(j.Id, tg.Id).Any(e => e.LogPath != null && File.Exists(e.LogPath)) && backupView.TestSelect(j.Name, tg.Name) && backupView.TestOpenNewestLog())
                                return;
                    File.WriteAllText(ShotFile + @".txt", @"kein Protokoll im Verlauf des Testordners");
                    finish();
                    return;
                case @"sichern:lauf":
                    ShotBackupRun(local, stem, after, finish);
                    return;
                default:
                    File.WriteAllText(ShotFile + @".txt", @"unbekannter Modus: " + mode);
                    finish();
                    return;
            }
        }

        /// <summary>sichern:lauf – siehe ShotBackup. Jeder Schritt startet über denselben Weg wie der Knopf (BackupView.TestRun)
        /// und geht weiter, wenn die Warteschlange leer ist und ihre Ereignisse verarbeitet sind.</summary>
        void ShotBackupRun(BackupJob local, string stem, Action<int, Action> after, Action finish)
        {
            var log = new System.Text.StringBuilder();
            Action<string> say = s => log.AppendLine(DateTime.Now.ToString(@"HH:mm:ss.fff") + @"  " + s);
            Action write = () => File.WriteAllText(ShotFile + @".txt", log.ToString());
            if (local == null) { say(@"kein Auftrag mit nur lokalen, vorhandenen Zielen"); write(); finish(); return; }
            string jn = local.Name, tn = local.Targets[0].Name, target = local.Targets[0].Path;
            Func<string> files = () =>
            {
                int src = local.Sources.Sum(s => Directory.Exists(s.Path) ? Directory.EnumerateFiles(s.Path, @"*", SearchOption.AllDirectories).Count() : 0);
                string cur = Path.Combine(target, TargetLayout.Current);
                int dst = Directory.Exists(cur) ? Directory.EnumerateFiles(cur, @"*", SearchOption.AllDirectories).Count() : 0;
                return @"Quelle " + src + @" Dateien, Ziel/aktuell " + dst + @" Dateien";
            };
            RunReport rep = null;
            backupQueue.Finished += (it, r) => rep = r;   // Hintergrund-Thread; gelesen erst, wenn die Warteschlange leer ist
            Form probe = null;
            backupView.WindowOpened += f => { if (f is ProbeForm) probe = f; };
            Action<RunKind, Action, Action> step = (kind, onRunning, then) =>
            {
                rep = null;
                backupView.TestSelect(jn, null);
                say(@"Knopf: " + BackupStatus.KindText(kind));
                backupView.TestRun(kind);
                bool seen = false;
                var poll = new System.Windows.Forms.Timer { Interval = 50 };
                poll.Tick += delegate
                {
                    var cur = backupQueue.Current;
                    if (!seen && cur != null && cur.State == QueueState.Running) { seen = true; if (onRunning != null) onRunning(); }
                    if (backupQueue.Busy || rep == null) return;
                    poll.Stop(); poll.Dispose();
                    var r = rep;
                    // erst die schon eingereihten Ereignisse der Warteschlange verarbeiten lassen (Liste, Verlauf, Fenster)
                    BeginInvoke((Action)delegate
                    {
                        say(@"  Ergebnis " + r.Result + (r.Cancelled ? @" (abgebrochen)" : @"") + @", neu " + r.New + @", geändert " + r.Changed +
                            @", gelöscht " + r.Deleted + @", geplant " + r.Planned.Count + @", Fehler: " + string.Join(@" | ", r.Errors));
                        say(@"  Zustand in der Liste: Ziel " + backupView.TestStateText(jn, tn) + @" / Auftrag " + backupView.TestStateText(jn, null));
                        say(@"  Statuszeile: " + lblStatus.Text);
                        say(@"  " + files());
                        then();
                    });
                };
                poll.Start();
            };
            after(30 * 60 * 1000, delegate { say(@"Zeitüberschreitung"); write(); finish(); });
            say(@"Start: " + files());
            // 1. Probelauf: Fenster mit den geplanten Änderungen
            step(RunKind.DryRun, null, delegate
            {
                if (probe != null) { SaveDialogShot(probe, stem + @"_probe.png"); probe.Close(); say(@"  Fenster Probelauf fotografiert"); }
                else say(@"  FEHLER: kein Fenster Probelauf");
                // 2. Jetzt sichern, beim Übertragen „Abbrechen“ in der Statuszeile
                step(RunKind.Regular, delegate
                {
                    var item = backupQueue.Current;
                    // beim Übertragen zeigt rclone „… von … übertragen“
                    string sent = L.F("{0} von {1} übertragen", @"", @"").Trim();
                    sent = sent.Substring(sent.LastIndexOf(' ') + 1);
                    var w = new System.Windows.Forms.Timer { Interval = 20 };
                    int ticks = 0;
                    w.Tick += delegate
                    {
                        var p = backupQueue.Progress;
                        string text = p != null ? p.Text : null;
                        if (backupQueue.Current == null || !ReferenceEquals(backupQueue.Current, item)) { w.Stop(); w.Dispose(); say(@"  Lauf endete vor dem Abbrechen"); return; }
                        // mitten im Übertragen: sobald die ersten Dateien im Testziel unter „aktuell“ liegen
                        bool copying = text != null && text.EndsWith(sent);
                        string akt = Path.Combine(target, TargetLayout.Current);
                        bool some = copying && Directory.Exists(akt) && Directory.EnumerateFiles(akt, @"*", SearchOption.AllDirectories).Any();
                        if (!some && ++ticks < 1500) return;
                        w.Stop(); w.Dispose();
                        say(@"  Abbrechen (Statuszeile) bei: " + text + @" – Knopf aktiv: " + btnCancel.Enabled);
                        btnCancel.PerformClick();
                    };
                    w.Start();
                }, delegate
                {
                    SaveShot(this, stem + @"_abgebrochen.png");
                    // 3. Jetzt sichern: setzt fort
                    step(RunKind.Regular, delegate { after(300, delegate { SaveShot(this, stem + @"_laeuft.png"); say(@"  Foto während des Laufs"); }); }, delegate
                    {
                        // 4. Abgleichlauf
                        step(RunKind.Full, null, delegate
                        {
                            backupView.TestSelect(jn, tn);
                            after(500, delegate { SaveShot(this, ShotFile); write(); finish(); });
                        });
                    });
                });
            });
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        void ShowRecs(List<Rec> recs, string headline) { ShowRecs(recs, headline, false); }

        void ShowRecs(List<Rec> recs, string headline, bool keepFilter)
        {
            lblSummary.Text = headline;
            lblStart.Visible = false; view.Visible = true;
            btnQuick.Visible = false; quickRecs = null;
            sumLoading = true;
            gridSum.Rows.Clear();
            int i = gridSum.Rows.Add(L.T("Alle Einträge"), "",recs.Count.ToString("N0"), Fmt.Size(recs.Where(r => !r.IsDir).Sum(r => r.Size)));
            gridSum.Rows[i].Tag = new string[] { null, null };
            gridSum.Rows[i].DefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
            foreach (var cat in recs.GroupBy(r => r.Cat).OrderBy(g => g.Key))
            {
                i = gridSum.Rows.Add(L.T(cat.Key), L.T("(alle)"),cat.Count().ToString("N0"), Fmt.Size(cat.Where(r => !r.IsDir).Sum(r => r.Size)));
                gridSum.Rows[i].Tag = new string[] { cat.Key, null };
                gridSum.Rows[i].DefaultCellStyle.BackColor = Color.FromArgb(232, 238, 247);
                foreach (var pg in cat.GroupBy(r => r.Problem).OrderByDescending(g => g.Count()))
                {
                    i = gridSum.Rows.Add("", L.T(pg.Key),pg.Count().ToString("N0"), Fmt.Size(pg.Where(r => !r.IsDir).Sum(r => r.Size)));
                    gridSum.Rows[i].Tag = new string[] { cat.Key, pg.Key };
                }
            }
            gridSum.ClearSelection();
            if (gridSum.Rows.Count > 0) gridSum.Rows[0].Selected = true;
            sumLoading = false;
            shown = recs;
            shownScan = scan != null && ReferenceEquals(recs, scan.Recs);
            if (keepFilter) view.SetDataKeepFilter(recs); else view.SetData(recs);
        }

        // ---------- Markierte Einträge löschen ----------
        void DeleteSelected(List<Rec> sel, bool perm)
        {
            if (busy || sel.Count == 0 || BackupBlocks()) return;
            string title = perm ? L.T("Endgültig löschen") : L.T("In Quarantäne verschieben");
            if (!CheckSelection(sel, title)) return;
            string root = scanRoot;
            // derselbe Pfad kann mit mehreren Befunden in der Liste stehen
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var items = sel.Where(r => seen.Add(r.FullPath)).ToList();
            string qDir;
            if (!GetQuar(root, !perm, out qDir)) return;
            int dirs = items.Count(r => r.IsDir), files = items.Count - dirs, other = items.Count(r => r.Cat != C.Junk);
            string what = L.F("{0} Datei(en)", files.ToString("N0")) + (dirs > 0 ? " + " + L.F("{0} Ordner SAMT INHALT", dirs.ToString("N0")) : "") +
                " (" + Fmt.Size(items.Where(r => !r.IsDir).Sum(r => r.Size)) + (dirs > 0 ? " " + L.T("ohne Ordnerinhalte") : "") + ")";
            string msg = perm
                ? L.T("Diese Elemente werden ENDGÜLTIG gelöscht. Das kann nicht rückgängig gemacht werden:") + "\r\n" + what
                : L.T("Diese Elemente werden in den Quarantäne-Ordner verschoben:") + "\r\n" + what + "\r\n→ " + qDir + "\r\n\r\n" +
                  L.T("Von dort lassen sie sich über „Rückgängig…“ wiederherstellen.") + OtherDriveHint(root, qDir);
            if (other > 0) msg += "\r\n\r\n" + L.F("Achtung: {0} davon sind NICHT als Datenmüll eingestuft – das können Dateien mit echtem Inhalt sein.", other.ToString("N0"));
            msg += "\r\n\r\n" + L.T("Fortfahren?");
            string qRun = QuarTarget(qDir);
            bool warn = perm || other > 0 || dirs > 0;
            if (UiUtil.Box(this, msg, title, MessageBoxButtons.YesNo, warn ? MessageBoxIcon.Warning : MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            List<Rec> before = shown ?? new List<Rec>();
            List<Rec> res = null;
            RunBg(perm ? "Lösche …" : "Verschiebe in Quarantäne …", delegate (Progress p) { res = Engine.ExecDelete(items, qRun, perm, p); }, delegate
            {
                FinishPartial(title, before, res, perm ? "{0} Einträge konnten nicht gelöscht werden und stehen weiter in der Liste:"
                                                       : "{0} Einträge konnten nicht verschoben werden und stehen weiter in der Liste:");
            });
        }

        /// <summary>Gemeinsame Vorprüfung für Aktionen auf markierten Einträgen der Befundliste.</summary>
        bool CheckSelection(List<Rec> sel, string title)
        {
            if (scan == null || scanRoot == null || sel.Any(r => r.Cat == C.ResOk || r.Cat == C.ResErr || r.Cat == C.ResSkip))
            {
                UiUtil.Box(this, "Das ist nur in einer Befundliste möglich, nicht in einer Ergebnisliste.\r\n\r\nBitte zuerst „Einlesen & Auditieren“ ausführen.",
                    title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            if (!EnsurePath(true)) return false;
            string rootPrefix = scanRoot.EndsWith("\\") ? scanRoot : scanRoot + "\\";
            if (!string.Equals(check.Path, scanRoot, StringComparison.OrdinalIgnoreCase) ||
                sel.Any(r => !r.FullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)))
            {
                UiUtil.Box(this, "Die Liste gehört zu einem anderen Ordner als dem oben eingetragenen.\r\n\r\nBitte zuerst neu prüfen.", title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            return true;
        }

        /// <summary>Nach einer Aktion auf markierten Einträgen: CSV schreiben, erledigte Einträge aus der Liste nehmen, Filter behalten.</summary>
        void FinishPartial(string title, List<Rec> before, List<Rec> res, string failFormat)
        {
            // Ergebniszeilen tragen den ursprünglichen Ordner und Namen
            var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var goneDirs = new List<string>();
            foreach (Rec x in res)
            {
                if (x.Cat != C.ResOk || x.Action == "Verweis angepasst") continue;   // angepasste Dokumente bleiben an ihrem Platz
                gone.Add(x.FullPath);
                if (x.IsDir) goneDirs.Add(x.FullPath + "\\");
            }
            var rest = before.Where(r =>
            {
                string fp = r.FullPath;
                if (gone.Contains(fp)) return false;
                foreach (string d in goneDirs) if (fp.StartsWith(d, StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            }).ToList();
            // „Doppelter Name“ ist erledigt, sobald nur noch einer der gleichlautenden Namen übrig ist
            var single = new HashSet<string>(rest.Where(r => r.Problem == P.Dup)
                .GroupBy(r => r.Dir + "\\" + Rules.Key(r.Name), StringComparer.Ordinal)
                .Where(g => g.Select(r => r.Name).Distinct(StringComparer.Ordinal).Count() < 2).Select(g => g.Key), StringComparer.Ordinal);
            if (single.Count > 0) rest = rest.Where(r => r.Problem != P.Dup || !single.Contains(r.Dir + "\\" + Rules.Key(r.Name))).ToList();

            string csv = null;
            try { csv = Csv.Write(title, res, CsvDir(), null); lastCsv = csv; }
            catch (Exception ex) { UiUtil.Box(this, L.T("Die CSV-Datei konnte nicht geschrieben werden:") + "\r\n" + ex.Message, "CSV", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            string head = ResultHeadline(title, res);
            ShowRecs(rest, head + " · " + L.F("verbleibende Befunde: {0}", rest.Count.ToString("N0")), true);
            shownScan = true;   // Rest der Befundliste: bei geänderten Grenzwerten durch die neu bewertete Liste ersetzen
            if (csv != null) SetStatusFile(head + " · " + L.F("Ergebnis gespeichert: {0}", Path.GetFileName(csv)), csv);
            else lblStatus.Text = head;
            string skipWord = L.T("Übersprungen"), cancelWord = L.T("Abgebrochen");
            var failed = res.Where(r => r.Cat == C.ResErr || (r.Cat == C.ResSkip && (r.Status.StartsWith(skipWord) || r.Status.StartsWith(cancelWord)))).ToList();
            if (failed.Count > 0)
            {
                var firsts = failed.Take(8).Select(r => r.Name + ": " + r.Status);
                UiUtil.Box(this, L.F(failFormat, failed.Count.ToString("N0")) + "\r\n\r\n" + string.Join("\r\n", firsts.ToArray()) +
                    (failed.Count > 8 ? "\r\n…" : "") + (csv != null ? "\r\n\r\n" + L.F("Alle Details: {0}", csv) : ""), title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            UpdateScan(res);
        }

        // ---------- Namen der markierten Einträge reparieren ----------
        void RepairSelected(List<Rec> sel)
        {
            if (busy || sel.Count == 0 || BackupBlocks()) return;
            List<Rec> before = shown ?? new List<Rec>();
            // alle Namensbefunde zu den markierten Pfaden einbeziehen, damit der Grund vollständig ist
            var paths = new HashSet<string>(sel.Select(r => r.FullPath), StringComparer.Ordinal);
            var recs = before.Where(r => r.Cat == C.Name && paths.Contains(r.FullPath)).ToList();
            RenameSelected(sel, L.T("Namen reparieren"), delegate (Progress p) { return Engine.PlanRepair(recs, p); },
                "Bei Umlaut-Kodierung sieht der neue Name gleich aus – geändert wird nur die unsichtbare Kodierung der Umlaute.",
                "Für die markierten Einträge gibt es nichts mehr zu reparieren – die Namen sind inzwischen in Ordnung.");
        }

        void ShortenSelected(List<Rec> sel)
        {
            if (busy || sel.Count == 0 || BackupBlocks()) return;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var recs = sel.Where(r => r.Problem == P.LongName && seen.Add(r.FullPath)).ToList();
            Options opt = null;
            RenameSelected(sel, L.T("Dateinamen kürzen"), delegate (Progress p)
                {
                    return Engine.PlanShortNames(recs, opt, Abbr.Active(), p);
                },
                "Gekürzt wird auf die oben eingestellte Länge „Max. Dateiname“ (ohne Dateiendung). Nicht automatisch kürzbare Namen sind nicht angehakt.",
                "Für die markierten Einträge gibt es nichts zu kürzen.",
                delegate { opt = ReadOptions(); }, true);
        }

        void RenameSelected(List<Rec> sel, string title, Func<Progress, List<Proposal>> plan, string extraHint, string emptyMsg)
        {
            RenameSelected(sel, title, plan, extraHint, emptyMsg, null);
        }

        /// <param name="canReplan">true = im Vorschlagsfenster lassen sich Abkürzungen anlegen; die Vorschläge werden dann mit plan neu berechnet</param>
        void RenameSelected(List<Rec> sel, string title, Func<Progress, List<Proposal>> plan, string extraHint, string emptyMsg, Action prepare, bool canReplan = false)
        {
            if (!CheckSelection(sel, title)) return;
            if (prepare != null) prepare();   // erst nach der Pfadprüfung, dann sind die Einstellungen gültig
            List<Rec> before = shown ?? new List<Rec>();
            List<Proposal> props = null;
            RunBg("Erzeuge Vorschläge …", delegate (Progress p) { props = plan(p); }, delegate
            {
                if (progress.Cancel) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                if (props.Count == 0)
                {
                    lblStatus.Text = L.T("Nichts zu ändern.");
                    UiUtil.Box(this, emptyMsg, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                int doable = props.Count(x => x.Checked);
                if (cbImmediate.Checked)
                {
                    if (doable == 0)
                    {
                        UiUtil.Box(this, "Keiner der markierten Namen lässt sich automatisch ändern. Bitte die Option „Umbenennen ohne Einzelprüfung sofort ausführen“ abschalten und den neuen Namen im Vorschlagsdialog von Hand eintragen.",
                            title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        lblStatus.Text = L.T("Es wurde nichts geändert.");
                        return;
                    }
                    if (UiUtil.Box(this, L.F("{0} Umbenennungen werden ohne Einzelprüfung sofort ausgeführt.", doable.ToString("N0")) + "\r\n\r\n" + L.T("Fortfahren?"), title,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                }
                else
                {
                    using (var f = new ProposalForm(title + " – " + L.T("Vorschläge prüfen"), RenameHint(props, extraHint), props))
                    {
                        if (canReplan) f.Replan = delegate { return plan(new Progress()); };
                        f.MaxName = (int)numName.Value;
                        f.HintText = delegate { return RenameHint(props, extraHint); };
                        if (f.ShowDialog(this) != DialogResult.OK) { lblStatus.Text = L.T("Abgebrochen – es wurde nichts geändert."); return; }
                    }
                }
                List<Rec> res = null;
                Options ro = ReadOptions();
                string qRef;
                if (!RefQuar(ro.Root, out qRef)) return;
                RunBg("Benenne um …", delegate (Progress p) { res = RenameWithRefs(props, ro, qRef, p); }, delegate { FinishPartial(title, before, res, "{0} Einträge konnten nicht umbenannt werden und stehen weiter in der Liste:"); });
            });
        }

        void SelectSummary(string cat)
        {
            foreach (DataGridViewRow row in gridSum.Rows)
            {
                var t = row.Tag as string[];
                if (t != null && t[0] == cat && t[1] == null) { gridSum.ClearSelection(); row.Selected = true; return; }
            }
        }
    }
}
