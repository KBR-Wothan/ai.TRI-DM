using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace Aitri.Inbox
{
    /// <summary>
    /// Was das Job-Fenster braucht (implementiert von der Oberfläche, <see cref="UiHost"/>). Gerufen wird auf dem UI-Thread; Datei- und
    /// Systemzugriffe (Jobs, Plattform, Zustimmungen) macht das Fenster selbst im Hintergrund.
    /// </summary>
    public interface IJobWindowHost
    {
        /// <summary>Die Jobs des Einstellungsorts.</summary>
        JobStore Jobs { get; }

        /// <summary>Dateisystem und Systemanbindung (UNC-Pfade).</summary>
        IPlatform Platform { get; }

        /// <summary>Die geltenden KI-Einstellungen (Momentaufnahme, nur lesen).</summary>
        KiSettings KiSettings { get; }

        /// <summary>Der KI-Dienst (Beschreibung des Gesendeten, Zustimmungen im Tor); null = ohne KI.</summary>
        KiService? Ki { get; }

        /// <summary>
        /// Verschiebt die Dateien in den Ordner – als Auftrag über die Warteschlange (rückgängig machbar). <paramref name="moved"/>: bekommt
        /// nach dem Auftrag (auch nach Abbruch) auf einem Thread des Pools, was ganz verschoben wurde (Quelle → neuer Pfad).
        /// </summary>
        void EnqueueMove(IReadOnlyList<string> files, string targetDir, Action<IReadOnlyList<(string From, string To)>>? moved = null);

        /// <summary>Autostart-Eintrag nach der Regel prüfen, nachdem sich Zeitpläne geändert haben können (im Hintergrund).</summary>
        Task ApplyAutostartAsync();
    }

    /// <summary>
    /// Das Job-Fenster des Belegeingangs (Konzept 5.1, 5.6, 5.8, 5.9; Hauptkonzept 5.6 „Jobs immer änderbar“): ein Fenster zum Einrichten und
    /// zum Ändern mit allen Einstellungen der Tabelle 5.1 – Name; Ordner (eintippen oder „…“); Originale; ausgeschlossene Ablageordner (Liste);
    /// Zeitplan und „Beim Öffnen prüfen“; Texterkennung; Vorlage mit Bausteinknöpfen und Live-Beispiel aus den ersten Archivnamen; Hinweise;
    /// Höchstlängen (Name ohne Endung, gespeichert mit Endung: Wert + 4); Anbieter und Modell (eigene Route oder die der KI-Einstellungen,
    /// „Jedes Mal fragen“); was die KI bekommt; Ablegen; Grenzen; Beispielzahl; eigene Absenderliste oder die eines anderen Jobs. Die Box „Was
    /// gesendet wird“ (<see cref="InboxPrivacy"/>) ist immer sichtbar.
    /// <list type="bullet">
    /// <item><b>Vorautorisierung</b> (Regel 8): Einschalten von Zeitplan, „Beim Öffnen prüfen“ oder automatischem Ablegen, und jede Änderung,
    /// nach der die Vorautorisierung das Nötige nicht mehr deckt (<see cref="JobDefinition.PreauthCovers"/>), öffnet den
    /// <see cref="PreauthDialog"/>; abgebrochen oder nicht speicherbar bleiben die Schalter aus. „Erlaubnis entziehen“ nimmt sie sofort
    /// zurück (Tor, dann Job-Datei) und schaltet Zeitplan und Automatik aus. Hat die wirksame Route „Jedes Mal fragen“ (mit Anbieter), sagt
    /// das Fenster es dauerhaft und lässt die Schalter aus (R23) – stehen sie in der Job-Datei noch an, gilt das als ungespeichert
    /// (JobWindow.Preauth.cs).</item>
    /// <item><b>Speichern</b> (JobWindow.Save.cs): prüft Pflichtfelder und Ordner (<see cref="JobChanges.Validate"/>), löst Netzlaufwerke in
    /// UNC-Pfade auf, prüft den Namen, nennt die Folgen (<see cref="JobChanges.Describe"/>; neuer Job: in der Statuszeile) und fragt bei
    /// Ordnern mit Dateien „verschieben“ (Warteschlange) oder „liegen lassen“ – nur, was den Job gültig lässt; beide vermerken den bisherigen
    /// Ordner, wenn das geht (R37); danach Autostart, bei neuer Archivwurzel Neu-Einlesen im Hintergrund (abbrechbar; Schließen bricht ab)
    /// und bei einem neuen Job die Absender-Erstbefüllung (<see cref="SenderSeedDialog"/>).</item>
    /// </list>
    /// Nach dem Speichern bleibt das Fenster offen; Absenderliste und Gelerntes gibt es, sobald der Job gespeichert ist. Esc bzw. „Schließen“
    /// fragt bei ungespeicherten Änderungen nach. Ergebnis: <see cref="Saved"/>. Keine Datei-, Netz- oder Registry-Zugriffe auf dem UI-Thread.
    /// </summary>
    public partial class JobWindow : Overlay
    {
        static readonly JsonSerializerOptions SnapshotJson = new() { IncludeFields = true, Converters = { new JsonStringEnumConverter() } };
        static readonly string[] Tokens = [@"{Absender}", @"{Betreff}", @"{Datum:yyMMdd}", @"{Person}", @"{Objekt}", @"{Nummer}"];
        const int ExtensionLength = 4;   // „.pdf“: die Höchstlänge zeigt das Fenster ohne, gespeichert wird sie mit Endung
        const string TimeFormat = @"HH:mm";

        IJobWindowHost? _host;
        InboxJob _draft = new();
        InboxJob? _baseline;          // zuletzt gespeicherter (bzw. geladener) Stand; null = neuer, noch nie gespeicherter Job
        string? _oldName;             // Name in der Ablage; null = neu
        string _clean = "";           // Stand ohne ungespeicherte Änderungen (für die Rückfrage beim Schließen)
        bool _updating, _readOnly, _atInvalid, _consentForNewJob;
        int _busy;
        Task _preauthChain = Task.CompletedTask;
        readonly List<string?> _providerIds = new();   // je Eintrag der Anbieterwahl: null = wie in den KI-Einstellungen, "" = aus, sonst Id
        readonly List<string?> _sendersOf = new();     // je Eintrag der Absenderliste: null = eigene, sonst Name des Jobs
        List<string> _otherJobs = new();
        IReadOnlyList<ArchiveFile> _examples = [];

        public JobWindow()
        {
            InitializeComponent();
            foreach ((Label label, Control target) in new (Label, Control)[]
            {
                (NameLabel, NameBox), (InputLabel, InputBox), (ArchiveLabel, ArchiveBox), (TransferLabel, TransferBox), (ErrorLabel, ErrorBox),
                (ScheduleLabel, ScheduleBox), (TemplateLabel, TemplateBox), (HintsLabel, HintsBox),
                (ProviderLabel, ProviderBox), (ModelLabel, ModelBox), (PagesLabel, PagesBox), (FilingLabel, FilingBox), (SendersOfLabel, SendersOfBox),
            })
                label.Target = target;
            foreach (string token in Tokens)
            {
                var b = new Button { Content = token, Margin = new Avalonia.Thickness(0, 0, 6, 4) };
                Avalonia.Automation.AutomationProperties.SetName(b, L.F("Baustein {0} einfügen", token));
                b.Click += (_, _) => InsertToken(token);
                TokenPanel.Children.Add(b);
            }
            ScheduleBox.ItemsSource = new[] { L.T("aus"), L.T("alle … Minuten"), L.T("täglich um …"), L.T("beim Anmelden") };
            FilingBox.ItemsSource = new[] { L.T("immer über die Vorschlagsliste"), L.T("sicher erkannte automatisch ablegen") };
            PickFolder = PickWithSystemAsync;
            CopyTipsToLabels();
            Wire();
            WireLists();
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        }

        /// <summary>
        /// Mouse-over-Hilfe auch auf den Beschriftungen: Eine Beschriftung ohne eigene Hilfe bekommt die des Felds – über
        /// <see cref="Label.Target"/> oder, bei einer Beschriftung als Text, das Feld in derselben Zeile ihres Rasters.
        /// </summary>
        void CopyTipsToLabels()
        {
            foreach (Grid grid in this.GetLogicalDescendants().OfType<Grid>())
            {
                foreach (Control c in grid.Children)
                {
                    if (ToolTip.GetTip(c) != null || Grid.GetColumn(c) != 0) continue;
                    Control? field = c is Label { Target: Control t } ? t
                        : c is Label or TextBlock ? grid.Children.FirstOrDefault(x => x != c && Grid.GetRow(x) == Grid.GetRow(c) && Grid.GetColumn(x) == 1)
                        : null;
                    if (field is StackPanel panel) field = panel.Children.FirstOrDefault(x => ToolTip.GetTip(x) != null);
                    if (field != null && ToolTip.GetTip(field) is { } tip) ToolTip.SetTip(c, tip);
                }
            }
        }

        /// <param name="job">Der zu ändernde Job (bearbeitet wird eine Kopie); null = neuer Job.</param>
        /// <param name="host">Jobs, Plattform, KI und Warteschlange.</param>
        public JobWindow(InboxJob? job, IJobWindowHost host) : this()
        {
            _host = host;
            _draft = (job ?? new InboxJob()).Clone();
            _baseline = job?.Clone();
            _oldName = job?.Name;
            _readOnly = !host.Jobs.CanSave;
            KiSettings ki = host.KiSettings;
            string stored = Snapshot(_draft);
            // mit „Jedes Mal fragen“ läuft ohne Fenster nichts: so zeigen, wie es gilt – und ungespeichert (M8), damit Schließen fragt und
            // Speichern es auch in die Job-Datei schreibt
            bool forced = Locked(ki) && _draft.SwitchUnattendedOff();
            BuildProviderItems(ki);
            Fill();
            _clean = stored;
            if (forced)
                ShowStatus(L.T("Wegen ‚Jedes Mal fragen‘ sind Zeitplan und automatisches Ablegen hier aus – erst mit dem Speichern auch in der Job-Datei."), error: false);
            _ = LoadAsync();
        }

        /// <summary>Der zuletzt gespeicherte Stand (auch nach „Erlaubnis entziehen“); null = nichts gespeichert. Ergebnis des Fensters.</summary>
        public InboxJob? Saved { get; private set; }

        // für Tests
        internal InboxJob Draft => _draft;
        internal bool Ready { get; private set; }
        internal bool Idle => _busy == 0 && _preauthChain.IsCompleted && (_readTask?.IsCompleted ?? true);
        /// <summary>Gibt es ungespeicherte Änderungen? Vergleicht den Entwurf samt dem, was gerade in den Textfeldern steht – ohne etwas zu ändern.</summary>
        internal bool Dirty => !string.Equals(Snapshot(Pulled()), _clean, StringComparison.Ordinal);
        internal string StatusMessage => StatusText.Text ?? "";
        internal bool StatusIsError => StatusText.Classes.Contains(RenameRowView.ErrorClass);
        internal int ProviderIndexOf(string id) => _providerIds.IndexOf(id);
        internal int SendersOfIndexOf(string name) => _sendersOf.IndexOf(name);

        /// <summary>Ordnerwahl (Titel → gewählter Ordner oder null); Vorgabe: der Dialog des Systems. Für Tests ersetzbar.</summary>
        internal Func<string, Task<string?>> PickFolder { get; set; }

        public override void FocusInitial() => NameBox.Focus(NavigationMethod.Tab);

        /// <summary>Esc und Klick daneben schließen sofort nur ohne ungespeicherte Änderungen (sonst über <see cref="CloseAsync"/> mit Rückfrage).</summary>
        protected override bool CanCancel => _busy == 0 && !Dirty;

        static string Snapshot(InboxJob j) => JsonSerializer.Serialize<JobDefinition>(j, SnapshotJson);

        void MarkClean() => _clean = Snapshot(_draft);

        Window? Owner() => TopLevel.GetTopLevel(this) as Window;

        // ---------- Anzeige ----------

        void ShowHeading()
        {
            Heading.Text = _oldName == null ? L.T("Neuer Job – Belegeingang") : L.F("Job „{0}“ – Belegeingang", _oldName);
            Avalonia.Automation.AutomationProperties.SetName(this, Heading.Text);
            ReadOnlyHint.IsVisible = _readOnly;
            SendersButton.IsEnabled = LearnedButton.IsEnabled = _oldName != null && !_readOnly;
            ToolTip.SetTip(SendersButton, _oldName == null ? L.T("Erst speichern – dann gibt es die Absenderliste des Jobs.")
                : L.T("Bekannte Absender und ihre Schreibweise ansehen und bearbeiten"));
            ToolTip.SetTip(LearnedButton, _oldName == null ? L.T("Erst speichern – Gelerntes entsteht mit den Freigaben.")
                : L.T("Ansehen, was der Job aus Ihren Korrekturen gelernt hat"));
        }

        /// <summary>Alle Felder aus dem Entwurf (ohne dass die Änderungsereignisse etwas übernehmen).</summary>
        void Fill()
        {
            _updating = true;
            try
            {
                InboxJob j = _draft;
                NamingProfile n = j.Naming;
                NameBox.Text = j.Name;
                InputBox.Text = j.InputDir;
                ArchiveBox.Text = j.ArchiveRoot;
                TransferBox.Text = j.TransferDir;
                ErrorBox.Text = j.ErrorDir;
                OriginalsBox.Text = j.OriginalsDir;
                KeepOriginalsBox.IsChecked = j.KeepOriginals;
                KeepDaysBox.Value = j.KeepDays;
                ScheduleBox.SelectedIndex = (int)j.Schedule.Kind;
                MinutesBox.Value = Math.Max(1, j.Schedule.Minutes);
                AtBox.Text = j.Schedule.At.ToString(TimeFormat, CultureInfo.InvariantCulture);
                _atInvalid = false;
                RunOnStartBox.IsChecked = j.RunOnAppStart;
                FillLists(j);
                OcrDpiBox.Value = j.OcrDpi;
                OcrRotateBox.IsChecked = j.OcrRotate;
                OcrSkipTextBox.IsChecked = j.OcrSkipText;
                TemplateBox.Text = n.Template;
                HintsBox.Text = n.Hints;
                MaxNameBox.Value = Math.Clamp(n.MaxNameLength - ExtensionLength, (int)(MaxNameBox.Minimum), (int)MaxNameBox.Maximum);
                MaxPathBox.Value = Math.Clamp(j.MaxPathLength, (int)MaxPathBox.Minimum, (int)MaxPathBox.Maximum);
                PagesBox.Value = Math.Clamp(n.MaxPages, NamingProfile.MinPages, NamingProfile.MaxPagesLimit);
                ProviderBox.SelectedIndex = Math.Max(0, ProviderIndex(j.Route));
                ModelBox.Text = j.Route?.Model ?? "";
                AskEveryTimeBox.IsChecked = j.Route is { AskEveryTime: true, ProviderId.Length: > 0 };
                ImagesBox.IsChecked = j.SendPageImages;
                FilingBox.SelectedIndex = j.Filing == FilingMode.AutoSafe ? 1 : 0;
                MaxMbBox.Value = j.MaxMb;
                MaxPdfPagesBox.Value = j.MaxPdfPages;
                MaxExamplesBox.Value = j.MaxExamples;
                FillSendersOf();
            }
            finally { _updating = false; }
            ShowHeading();
            ShowSchedule();
            ShowTemplate();
            ShowKi();
            ShowReadOnly();
        }

        void ShowReadOnly()
        {
            if (!_readOnly) return;
            SaveButton.IsEnabled = false;
            RevokeButton.IsEnabled = false;
            ExcludedAdd.IsEnabled = OcrLanguageAdd.IsEnabled = false;
        }

        /// <summary>Anbieterwahl: wie in den KI-Einstellungen (mit dem Anbieter, der dort gilt), aus, jeder eingerichtete Anbieter; eine Id, die es nicht mehr gibt, bleibt sichtbar.</summary>
        void BuildProviderItems(KiSettings ki)
        {
            var items = new List<string>();
            _providerIds.Clear();
            KiRoute? featureRoute = ki.Routes?.GetValueOrDefault(KiFeature.Inbox);
            KiProviderConfig? featureProvider = featureRoute == null ? null : ki.Providers.Find(p => p.Id == featureRoute.ProviderId);
            items.Add(L.F("Wie in den KI-Einstellungen ({0})", featureProvider != null ? DisplayName(featureProvider) : L.T("kein Anbieter")));
            _providerIds.Add(null);
            items.Add(L.T("Aus – dieser Job benutzt keine KI"));
            _providerIds.Add("");
            foreach (KiProviderConfig p in ki.Providers)
            {
                items.Add(DisplayName(p) + (p.StaysLocal() ? @" · " + L.T("lokal") : ""));
                _providerIds.Add(p.Id);
            }
            if (_draft.Route is { ProviderId.Length: > 0 } own && !_providerIds.Contains(own.ProviderId))
            {
                items.Add(L.F("{0} (nicht mehr eingerichtet)", own.ProviderId));
                _providerIds.Add(own.ProviderId);
            }
            ProviderBox.ItemsSource = items;
        }

        static string DisplayName(KiProviderConfig p) => string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name;

        int ProviderIndex(KiRoute? route) => route == null ? 0 : _providerIds.IndexOf(route.ProviderId ?? "");

        /// <summary>Absenderliste: die eigene oder die eines anderen Jobs (ein Name, den es nicht mehr gibt, bleibt sichtbar).</summary>
        void FillSendersOf()
        {
            bool updating = _updating;
            _updating = true;
            try
            {
                var items = new List<string> { L.T("die eigene Liste dieses Jobs") };
                _sendersOf.Clear();
                _sendersOf.Add(null);
                foreach (string name in _otherJobs)
                {
                    items.Add(L.F("die Liste des Jobs „{0}“", name));
                    _sendersOf.Add(name);
                }
                if (_draft.SendersOf is { Length: > 0 } other && !_sendersOf.Any(n => string.Equals(n, other, StringComparison.OrdinalIgnoreCase)))
                {
                    items.Add(L.F("die Liste des Jobs „{0}“ (nicht gefunden)", other));
                    _sendersOf.Add(other);
                }
                SendersOfBox.ItemsSource = items;
                SendersOfBox.SelectedIndex = _draft.SendersOf is { Length: > 0 } s
                    ? Math.Max(0, _sendersOf.FindIndex(n => string.Equals(n, s, StringComparison.OrdinalIgnoreCase)))
                    : 0;
            }
            finally { _updating = updating; }
        }

        void ShowSchedule()
        {
            ScheduleKind k = _draft.Schedule.Kind;
            MinutesBox.IsVisible = MinutesText.IsVisible = k == ScheduleKind.EveryMinutes;
            AtBox.IsVisible = AtText.IsVisible = k == ScheduleKind.DailyAt;
        }

        /// <summary>Vorlage prüfen und das Live-Beispiel zeigen: aus den ersten Namen im Archiv, sonst ein ausgedachtes.</summary>
        void ShowTemplate()
        {
            string template = TemplateBox.Text ?? "";
            string? problem = NamingTemplate.Check(template);
            TemplateProblem.Text = problem == null ? "" : L.F("Die Vorlage ist fehlerhaft: {0}", problem);
            TemplateProblem.IsVisible = problem != null;
            if (problem != null)
            {
                TemplateExample.Text = "";
                return;
            }
            var lines = new List<string>();
            foreach (ArchiveFile f in _examples)
            {
                var fields = new NamingFields(f.Sender, null, f.Subject, f.Date?.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture),
                    f.Date == null ? @"unknown" : @"full", null, null, null, new Dictionary<string, Certainty>(), "");
                lines.Add(L.F("Beispiel aus dem Archiv: „{0}“ wird zu „{1}“", f.Name, NamingTemplate.Render(template, fields, out _) + @".pdf"));
            }
            if (lines.Count == 0)
            {
                var sample = new NamingFields(L.T("Stadtwerke Musterstadt"), null, L.T("Abrechnung Strom"), DateTime.Today.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture),
                    @"full", null, null, null, new Dictionary<string, Certainty>(), "");
                lines.Add(L.F("Beispiel: {0}", NamingTemplate.Render(template, sample, out _) + @".pdf"));
            }
            TemplateExample.Text = string.Join("\n", lines);
        }

        /// <summary>„Was gesendet wird“, „Jedes Mal fragen“ (Hinweis und Sperre), Modell, Vorautorisierung.</summary>
        void ShowKi()
        {
            KiSettings ki = _host?.KiSettings ?? new KiSettings();
            KiRoute? route = _draft.EffectiveRoute(ki);
            KiProviderConfig? provider = route == null || string.IsNullOrEmpty(route.ProviderId) ? null : ki.Providers.Find(p => p.Id == route.ProviderId);
            PrivacyText.Text = provider != null
                ? InboxPrivacy.Describe(provider, _draft.Naming.MaxPages, _draft.SendPageImages)
                : L.T("Ohne KI-Anbieter sendet dieser Job nichts: Die Dateien werden geprüft und texterkannt und warten im Transferordner auf Benennung von Hand.");

            bool locked = Locked(ki);
            // I3: der Belegeingang sendet mit „Jedes Mal fragen“ nie – auch nicht aus dem Fenster (es gibt dort keine Rückfrage je Senden)
            AskEveryTimeHint.Text = InboxRunner.AskEveryTimeText + " " + L.T("Zeitplan und automatisches Ablegen sind aus.");
            AskEveryTimeHint.IsVisible = locked;
            ScheduleBox.IsEnabled = RunOnStartBox.IsEnabled = FilingBox.IsEnabled = !locked && !_readOnly;

            bool own = _draft.Route is { ProviderId.Length: > 0 };
            ModelBox.IsEnabled = AskEveryTimeBox.IsEnabled = own && !_readOnly;
            KiProviderConfig? ownProvider = own ? ki.Providers.Find(p => p.Id == _draft.Route!.ProviderId) : null;
            string model = ownProvider == null ? "" : KiService.ModelFor(ownProvider, new KiRoute());
            ModelBox.PlaceholderText = own ? (model.Length > 0 ? model : L.T("Modell")) : L.T("wie in den KI-Einstellungen");

            ShowPreauth(ki, locked);
        }

        void ShowPreauth(KiSettings ki, bool locked)
        {
            JobPreauth? p = _draft.Preauth;
            RevokeButton.IsEnabled = p != null && !_readOnly;
            if (p == null)
            {
                PreauthText.Text = locked ? L.T("Keine Erlaubnis für Läufe ohne Fenster.")
                    : L.T("Keine Erlaubnis für Läufe ohne Fenster – Zeitplan und automatisches Ablegen fragen beim Einschalten danach.");
                return;
            }
            var what = new List<string> { L.T("Senden") };
            if (p.Scheduled) what.Add(L.T("ohne Fenster (Zeitplan, Beim Öffnen prüfen)"));
            if (p.AutoChanges) what.Add(L.T("sicher erkannte Belege automatisch ablegen"));
            KiProviderConfig? provider = ki.Providers.Find(x => x.Id == p.ProviderId);
            string text = L.F("Erlaubt am {0}: {1} – an {2}, Modell {3}.", p.ConfirmedUtc.ToLocalTime().ToString(@"g", FileColumns.Culture),
                string.Join(", ", what), provider != null ? DisplayName(provider) : p.ProviderId, p.Model);
            if (!_draft.PreauthCovers(ki))
                text += " " + L.T("Sie deckt die jetzigen Einstellungen nicht ab (z. B. anderer Anbieter, anderes Modell oder mehr Daten) – ohne erneute Bestätigung sendet der Job ohne Fenster nichts.");
            PreauthText.Text = text;
        }

        void ShowStatus(string text, bool error)
        {
            StatusText.Text = text;
            StatusText.Classes.Set(RenameRowView.ErrorClass, error);
        }

        // ---------- Eingaben ----------

        /// <summary>Verdrahtet die Felder mit dem Entwurf: jede Eingabe steht sofort darin (Ereignisse beim Füllen zählen nicht).</summary>
        void Wire()
        {
            void Text(TextBox box, Action<string> set) => box.TextChanged += (_, _) =>
            {
                if (_updating) return;
                set(box.Text ?? "");
            };
            void Check(CheckBox box, Action<bool> set) => box.IsCheckedChanged += (_, _) =>
            {
                if (_updating) return;
                set(box.IsChecked == true);
            };
            void Number(NumericUpDown box, Action<int> set) => box.ValueChanged += (_, e) =>
            {
                if (_updating || e.NewValue is not decimal v) return;
                set((int)Math.Round(v));
            };

            Text(NameBox, v => _draft.Name = v);
            Text(InputBox, v => _draft.InputDir = v);
            Text(ArchiveBox, v => _draft.ArchiveRoot = v);
            Text(TransferBox, v => _draft.TransferDir = v);
            Text(ErrorBox, v => _draft.ErrorDir = v);
            Text(OriginalsBox, v => _draft.OriginalsDir = v);
            Check(KeepOriginalsBox, v => _draft.KeepOriginals = v);
            Number(KeepDaysBox, v => _draft.KeepDays = v);
            Number(OcrDpiBox, v => _draft.OcrDpi = v);
            Check(OcrRotateBox, v => _draft.OcrRotate = v);
            Check(OcrSkipTextBox, v => _draft.OcrSkipText = v);
            Text(TemplateBox, v =>
            {
                _draft.Naming.Template = v;
                ShowTemplate();
            });
            Text(HintsBox, v => _draft.Naming.Hints = v);
            Number(MaxNameBox, v => _draft.Naming.MaxNameLength = v + ExtensionLength);
            Number(MaxPathBox, v => _draft.MaxPathLength = v);
            Number(PagesBox, v =>
            {
                _draft.Naming.MaxPages = v;
                ShowKi();
            });
            Number(MaxMbBox, v => _draft.MaxMb = v);
            Number(MaxPdfPagesBox, v => _draft.MaxPdfPages = v);
            Number(MaxExamplesBox, v => _draft.MaxExamples = v);
            Text(ModelBox, v =>
            {
                // die Vorautorisierung prüft das Speichern – nicht bei jedem Tastendruck fragen
                if (_draft.Route != null) _draft.Route.Model = v.Trim();
                ShowKi();
            });

            ScheduleBox.SelectionChanged += (_, _) =>
            {
                if (_updating || ScheduleBox.SelectedIndex < 0) return;
                _draft.Schedule = _draft.Schedule with { Kind = (ScheduleKind)ScheduleBox.SelectedIndex };
                ShowSchedule();
                KiRelevantChange();
            };
            Number(MinutesBox, v => _draft.Schedule = _draft.Schedule with { Minutes = Math.Max(1, v) });
            AtBox.TextChanged += (_, _) =>
            {
                if (!_updating) PullAt();
            };
            Check(RunOnStartBox, v =>
            {
                _draft.RunOnAppStart = v;
                KiRelevantChange();
            });
            FilingBox.SelectionChanged += (_, _) =>
            {
                if (_updating || FilingBox.SelectedIndex < 0) return;
                _draft.Filing = FilingBox.SelectedIndex == 1 ? FilingMode.AutoSafe : FilingMode.ProposalList;
                KiRelevantChange();
            };
            Check(ImagesBox, v =>
            {
                _draft.SendPageImages = v;
                KiRelevantChange();
            });
            ProviderBox.SelectionChanged += (_, _) =>
            {
                if (_updating || ProviderBox.SelectedIndex < 0 || ProviderBox.SelectedIndex >= _providerIds.Count) return;
                string? id = _providerIds[ProviderBox.SelectedIndex];
                KiRoute? before = _draft.Route;
                if (id == null) _draft.Route = null;
                else if (before == null || !string.Equals(before.ProviderId, id, StringComparison.Ordinal))
                    _draft.Route = new KiRoute { ProviderId = id, Effort = before?.Effort ?? "", AskEveryTime = id.Length > 0 && AskEveryTimeBox.IsChecked == true };   // „Aus“: ohne Anbieter kein „Jedes Mal fragen“ (I1)
                _updating = true;
                try
                {
                    // ein Modell gehört zu seinem Anbieter
                    ModelBox.Text = _draft.Route?.Model ?? "";
                    AskEveryTimeBox.IsChecked = _draft.Route is { AskEveryTime: true, ProviderId.Length: > 0 };
                }
                finally { _updating = false; }
                KiRelevantChange();
            };
            Check(AskEveryTimeBox, v =>
            {
                if (_draft.Route != null) _draft.Route.AskEveryTime = v;
                KiRelevantChange();
            });
            SendersOfBox.SelectionChanged += (_, _) =>
            {
                if (_updating || SendersOfBox.SelectedIndex < 0 || SendersOfBox.SelectedIndex >= _sendersOf.Count) return;
                _draft.SendersOf = _sendersOf[SendersOfBox.SelectedIndex];
            };

            foreach ((Button pick, TextBox box, string title) in new (Button, TextBox, string)[]
            {
                (InputPick, InputBox, L.T("Eingangsordner wählen")), (ArchivePick, ArchiveBox, L.T("Ablageordner wählen")),
                (TransferPick, TransferBox, L.T("Transferordner wählen")), (ErrorPick, ErrorBox, L.T("Fehlerordner wählen")),
                (OriginalsPick, OriginalsBox, L.T("Ordner der Originale wählen")),
            })
                pick.Click += (_, _) => _ = PickIntoAsync(box, title);

            RevokeButton.Click += (_, _) => _ = RevokeAsync();
            SendersButton.Click += (_, _) => _ = EditSendersAsync();
            LearnedButton.Click += (_, _) => _ = ShowLearnedAsync();
            CancelReadButton.Click += (_, _) => _reading?.Cancel();
            SaveButton.Click += (_, _) => _ = SaveAsync();
            CloseButton.Click += (_, _) => _ = CloseAsync();
        }

        bool TryParseAt(out TimeOnly at)
            => TimeOnly.TryParseExact((AtBox.Text ?? "").Trim(), [@"HH:mm", @"H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out at);

        void PullAt()
        {
            _atInvalid = !TryParseAt(out TimeOnly at);
            if (!_atInvalid) _draft.Schedule = _draft.Schedule with { At = at };
        }

        /// <summary>
        /// Die Textfelder in den Entwurf – vor Speichern und Schließen: TextChanged kommt erst über die Warteschlange des UI-Threads, ein eben
        /// gesetzter Text stünde sonst noch nicht darin. Die Felder zeigen immer den Entwurf (das Fenster setzt beide zusammen), das Übernehmen
        /// ändert also nur, was eingegeben ist.
        /// </summary>
        void PullTexts()
        {
            if (_updating || _host == null) return;
            CopyTexts(_draft);
            _atInvalid = !TryParseAt(out _);
        }

        /// <summary>Eine Kopie des Entwurfs mit dem, was gerade in den Textfeldern steht – der Entwurf selbst bleibt (für <see cref="Dirty"/>).</summary>
        InboxJob Pulled()
        {
            InboxJob j = _draft.Clone();
            if (!_updating && _host != null) CopyTexts(j);
            return j;
        }

        void CopyTexts(InboxJob j)
        {
            j.Name = NameBox.Text ?? "";
            j.InputDir = InputBox.Text ?? "";
            j.ArchiveRoot = ArchiveBox.Text ?? "";
            j.TransferDir = TransferBox.Text ?? "";
            j.ErrorDir = ErrorBox.Text ?? "";
            j.OriginalsDir = OriginalsBox.Text ?? "";
            CopyLists(j);
            j.Naming.Template = TemplateBox.Text ?? "";
            j.Naming.Hints = HintsBox.Text ?? "";
            if (j.Route != null) j.Route.Model = (ModelBox.Text ?? "").Trim();
            if (TryParseAt(out TimeOnly at)) j.Schedule = j.Schedule with { At = at };
        }

        void InsertToken(string token)
        {
            string text = TemplateBox.Text ?? "";
            int at = Math.Clamp(TemplateBox.CaretIndex, 0, text.Length);
            TemplateBox.Text = text.Insert(at, token);
            TemplateBox.CaretIndex = at + token.Length;
            TemplateBox.Focus(NavigationMethod.Tab);
        }

        async Task PickIntoAsync(TextBox box, string title)
        {
            string? dir = await PickFolder(title);
            if (dir == null || IsClosed) return;
            box.Text = dir;
            box.Focus(NavigationMethod.Tab);
        }

        /// <summary>Ordnerwahl des Systems; nur Ordner mit lokalem Pfad (auch Netzlaufwerke) lassen sich verwenden.</summary>
        async Task<string?> PickWithSystemAsync(string title)
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
            IStorageFolder? folder = (await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false })).FirstOrDefault();
            if (folder == null) return null;
            using (folder)
            {
                string? path = folder.TryGetLocalPath();
                if (path == null) ShowStatus(L.T("Nur Ordner mit einem lokalen Pfad lassen sich verwenden."), error: true);
                return path;
            }
        }

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
            if (this.GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsDropDownOpen)) return;   // Esc schließt zuerst die Auswahlliste
            e.Handled = true;
            _ = CloseAsync();
        }

        /// <summary>Schließen: mit ungespeicherten Änderungen erst fragen (Standard: zurück ins Fenster).</summary>
        async Task CloseAsync()
        {
            if (_busy > 0 || IsClosed) return;
            PullTexts();
            if (Dirty)
            {
                bool discard = await AskAsync(L.T("Die Änderungen am Job sind nicht gespeichert.") + "\n" + L.T("Schließen und die Änderungen verwerfen?"),
                    L.T("_Verwerfen"), L.T("_Zurück"), yesIsDefault: false);
                if (!discard || IsClosed) return;
            }
            ForgetUnsavedConsent();
            _reading?.Cancel();   // ein laufendes Einlesen endet mit dem Fenster – der nächste Lauf liest das Archiv ein (M4)
            Close(Saved);
        }

        Task<bool> AskAsync(string message, string yes, string no, bool yesIsDefault)
            => Owner() is { } owner ? ConfirmDialog.AskAsync(owner, message, yes, no, yesIsDefault) : Task.FromResult(false);

        void SetBusy(bool busy) => _busy = Math.Max(0, _busy + (busy ? 1 : -1));

        // ---------- Laden ----------

        /// <summary>Im Hintergrund: die Namen der anderen Jobs (für „Welche Absenderliste“) und die ersten Archivnamen (Live-Beispiel).</summary>
        async Task LoadAsync()
        {
            if (_host is not { } host) return;
            JobStore store = host.Jobs;
            Guid id = _draft.Id;
            string? name = _oldName;
            try
            {
                (List<string> others, IReadOnlyList<ArchiveFile> examples) = await Task.Run(() =>
                {
                    List<string> o = store.All().Where(j => j.Id != id && j is InboxJob).Select(j => j.Name).ToList();
                    IReadOnlyList<ArchiveFile> ex = [];
                    if (name != null && ArchiveIndex.Load(store.DirOf(name)) is { } index)
                        ex = index.Files.Where(f => !string.IsNullOrWhiteSpace(f.Sender)).Take(2).ToList();
                    return (o, ex);
                });
                _otherJobs = others;
                _examples = examples;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ShowStatus(L.F("Die Jobs ließen sich nicht lesen: {0}", e.Message), error: true);
            }
            if (!IsClosed)
            {
                FillSendersOf();
                ShowTemplate();
            }
            Ready = true;
        }
    }
}
