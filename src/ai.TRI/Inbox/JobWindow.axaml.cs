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

        /// <summary>Verschiebt die Dateien in den Ordner – als Auftrag über die Warteschlange (rückgängig machbar).</summary>
        void EnqueueMove(IReadOnlyList<string> files, string targetDir);

        /// <summary>Autostart-Eintrag nach der Regel prüfen, nachdem sich Zeitpläne geändert haben können (im Hintergrund).</summary>
        Task ApplyAutostartAsync();
    }

    /// <summary>
    /// Das Job-Fenster des Belegeingangs (Konzept 5.1, 5.6, 5.8, 5.9; Hauptkonzept 5.6 „Jobs immer änderbar“): ein Fenster zum Einrichten und
    /// zum Ändern mit allen Einstellungen der Tabelle 5.1 – Name; Ordner (eintippen oder „…“); Originale; ausgeschlossene Archivordner;
    /// Zeitplan und „Beim Öffnen prüfen“; Texterkennung; Vorlage mit Bausteinknöpfen und Live-Beispiel aus den ersten Archivnamen; Hinweise;
    /// Höchstlängen (Name ohne Endung, gespeichert mit Endung: Wert + 4); Anbieter und Modell (eigene Route oder die der KI-Einstellungen,
    /// „Jedes Mal fragen“); was die KI bekommt; Ablegen; Grenzen; Beispielzahl; eigene Absenderliste oder die eines anderen Jobs. Die Box „Was
    /// gesendet wird“ (<see cref="InboxPrivacy"/>) ist immer sichtbar.
    /// <list type="bullet">
    /// <item><b>Vorautorisierung</b> (Regel 8): Einschalten von Zeitplan, „Beim Öffnen prüfen“ oder automatischem Ablegen, und jede Änderung,
    /// nach der die Vorautorisierung das Nötige nicht mehr deckt (<see cref="JobDefinition.PreauthCovers"/>), öffnet den
    /// <see cref="PreauthDialog"/>; abgebrochen oder nicht speicherbar bleiben die Schalter aus. „Erlaubnis entziehen“ nimmt sie sofort
    /// zurück (gespeichert) und schaltet Zeitplan und Automatik aus. Hat die wirksame Route „Jedes Mal fragen“, sagt das Fenster es dauerhaft
    /// und lässt die Schalter aus (R23).</item>
    /// <item><b>Speichern</b> (JobWindow.Save.cs): prüft Pflichtfelder und Ordner (<see cref="JobChanges.Validate"/>), löst Netzlaufwerke in
    /// UNC-Pfade auf, prüft den Namen, nennt die Folgen (<see cref="JobChanges.Describe"/>) und fragt bei Ordnern mit Dateien „verschieben“
    /// (Warteschlange) oder „liegen lassen“ – beide vermerken den bisherigen Ordner, wenn frei (R37); danach Autostart, bei neuer Archivwurzel Neu-Einlesen im Hintergrund und bei
    /// einem neuen Job die Absender-Erstbefüllung (<see cref="SenderSeedDialog"/>).</item>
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
                (ScheduleLabel, ScheduleBox), (OcrLanguagesLabel, OcrLanguagesBox), (TemplateLabel, TemplateBox), (HintsLabel, HintsBox),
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
            Wire();
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        }

        /// <param name="job">Der zu ändernde Job (bearbeitet wird eine Kopie); null = neuer Job.</param>
        /// <param name="host">Jobs, Plattform, KI und Warteschlange.</param>
        public JobWindow(InboxJob? job, IJobWindowHost host) : this()
        {
            _host = host;
            _draft = job?.Clone() ?? new InboxJob();
            _baseline = job?.Clone();
            _oldName = job?.Name;
            _readOnly = !host.Jobs.CanSave;
            KiSettings ki = host.KiSettings;
            if (Locked(ki))
            {
                // mit „Jedes Mal fragen“ läuft ohne Fenster nichts: so zeigen, wie es gilt (und so speichern)
                Off(_draft);
                if (_baseline != null) Off(_baseline);
            }
            BuildProviderItems(ki);
            Fill();
            MarkClean();
            _ = LoadAsync();
        }

        /// <summary>Der zuletzt gespeicherte Stand (auch nach „Erlaubnis entziehen“); null = nichts gespeichert. Ergebnis des Fensters.</summary>
        public InboxJob? Saved { get; private set; }

        // für Tests
        internal InboxJob Draft => _draft;
        internal bool Ready { get; private set; }
        internal bool Idle => _busy == 0 && _preauthChain.IsCompleted && (_readTask?.IsCompleted ?? true);
        internal bool Dirty
        {
            get
            {
                PullTexts();
                return !string.Equals(Snapshot(_draft), _clean, StringComparison.Ordinal);
            }
        }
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
            ToolTip.SetTip(SendersButton, _oldName == null ? L.T("Erst speichern – dann gibt es die Absenderliste des Jobs.") : null);
            ToolTip.SetTip(LearnedButton, _oldName == null ? L.T("Erst speichern – Gelerntes entsteht mit den Freigaben.") : null);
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
                ExcludedBox.Text = string.Join("\n", j.Excluded);
                ScheduleBox.SelectedIndex = (int)j.Schedule.Kind;
                MinutesBox.Value = Math.Max(1, j.Schedule.Minutes);
                AtBox.Text = j.Schedule.At.ToString(TimeFormat, CultureInfo.InvariantCulture);
                _atInvalid = false;
                RunOnStartBox.IsChecked = j.RunOnAppStart;
                OcrLanguagesBox.Text = j.OcrLanguages;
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
                AskEveryTimeBox.IsChecked = j.Route?.AskEveryTime == true;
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
            AskEveryTimeHint.Text = L.T("Mit ‚Jedes Mal fragen‘ kann dieser Job nicht ohne Fenster laufen – Zeitplan und automatisches Ablegen sind deshalb aus.");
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
            Text(ExcludedBox, v => _draft.Excluded = Lines(v));
            Text(OcrLanguagesBox, v => _draft.OcrLanguages = v);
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
                    _draft.Route = new KiRoute { ProviderId = id, Effort = before?.Effort ?? "", AskEveryTime = AskEveryTimeBox.IsChecked == true };
                _updating = true;
                try
                {
                    // ein Modell gehört zu seinem Anbieter
                    ModelBox.Text = _draft.Route?.Model ?? "";
                    AskEveryTimeBox.IsChecked = _draft.Route?.AskEveryTime == true;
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
                (InputPick, InputBox, L.T("Eingangsordner wählen")), (ArchivePick, ArchiveBox, L.T("Archivordner wählen")),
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

        /// <summary>Je Zeile ein Eintrag, ohne Leerraum außen und ohne leere Zeilen.</summary>
        static List<string> Lines(string? text) => (text ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();

        void PullAt()
        {
            _atInvalid = !TimeOnly.TryParseExact((AtBox.Text ?? "").Trim(), [@"HH:mm", @"H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly at);
            if (!_atInvalid) _draft.Schedule = _draft.Schedule with { At = at };
        }

        /// <summary>
        /// Die Textfelder in den Entwurf – vor Speichern, Schließen und dem Vergleich auf Ungespeichertes: TextChanged kommt erst über die
        /// Warteschlange des UI-Threads, ein eben gesetzter Text stünde sonst noch nicht darin. Die Felder zeigen immer den Entwurf (das Fenster
        /// setzt beide zusammen), das Übernehmen ändert also nur, was eingegeben ist.
        /// </summary>
        void PullTexts()
        {
            if (_updating || _host == null) return;
            _draft.Name = NameBox.Text ?? "";
            _draft.InputDir = InputBox.Text ?? "";
            _draft.ArchiveRoot = ArchiveBox.Text ?? "";
            _draft.TransferDir = TransferBox.Text ?? "";
            _draft.ErrorDir = ErrorBox.Text ?? "";
            _draft.OriginalsDir = OriginalsBox.Text ?? "";
            _draft.Excluded = Lines(ExcludedBox.Text);
            _draft.OcrLanguages = OcrLanguagesBox.Text ?? "";
            _draft.Naming.Template = TemplateBox.Text ?? "";
            _draft.Naming.Hints = HintsBox.Text ?? "";
            if (_draft.Route != null) _draft.Route.Model = (ModelBox.Text ?? "").Trim();
            PullAt();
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
            Close(Saved);
        }

        /// <summary>Ein neuer Job, der nie gespeichert wurde, hinterlässt keine Zustimmung im Tor (im Hintergrund, Fehler nur im Protokoll).</summary>
        void ForgetUnsavedConsent()
        {
            if (!_consentForNewJob || _oldName != null || _host?.Ki is not { } ki) return;
            _consentForNewJob = false;
            string jobId = _draft.Id.ToString(@"N");
            _ = Task.Run(() =>
            {
                try { ki.Gate.Revoke(KiFeature.Inbox, jobId); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(@"JobWindow: " + e.GetType().Name); }
            });
        }

        Task<bool> AskAsync(string message, string yes, string no, bool yesIsDefault)
            => Owner() is { } owner ? ConfirmDialog.AskAsync(owner, message, yes, no, yesIsDefault) : Task.FromResult(false);

        void SetBusy(bool busy) => _busy = Math.Max(0, _busy + (busy ? 1 : -1));

        // ---------- Vorautorisierung ----------

        /// <summary>„Jedes Mal fragen“ auf der wirksamen Route: ohne Fenster läuft nichts (R23).</summary>
        bool Locked(KiSettings ki) => _draft.EffectiveRoute(ki) is { AskEveryTime: true };

        /// <summary>Zeitplan, „Beim Öffnen prüfen“ und automatisches Ablegen aus.</summary>
        static void Off(InboxJob j)
        {
            j.Schedule = j.Schedule with { Kind = ScheduleKind.Off };
            j.RunOnAppStart = false;
            j.Filing = FilingMode.ProposalList;
        }

        void SwitchesOff()
        {
            Off(_draft);
            bool updating = _updating;
            _updating = true;
            try
            {
                ScheduleBox.SelectedIndex = 0;
                RunOnStartBox.IsChecked = false;
                FilingBox.SelectedIndex = 0;
            }
            finally { _updating = updating; }
            ShowSchedule();
        }

        /// <summary>Nach einer Änderung, die mehr senden oder ohne Rückfrage ändern lassen kann: der Reihe nach prüfen, ob die Erlaubnis noch reicht.</summary>
        void KiRelevantChange()
        {
            ShowKi();
            Task previous = _preauthChain;
            _preauthChain = CheckAfterAsync(previous);
        }

        async Task CheckAfterAsync(Task previous)
        {
            await previous;
            if (!IsClosed) await EnsurePreauthAsync();
        }

        /// <summary>
        /// Mit „Jedes Mal fragen“: Schalter aus. Sonst, wenn Zeitplan, „Beim Öffnen prüfen“ oder Automatik an sind, ein Anbieter gilt und die
        /// Vorautorisierung das nicht deckt: fragen (<see cref="PreauthDialog"/>); abgebrochen oder nicht gespeichert: Schalter aus. False, wenn
        /// dabei Schalter ausgeschaltet wurden. Ohne Anbieter sendet der Job nichts – dann braucht er keine Erlaubnis.
        /// </summary>
        async Task<bool> EnsurePreauthAsync()
        {
            if (_host == null) return true;
            KiSettings ki = _host.KiSettings;
            JobPreauth needs = _draft.Needs(ki);
            bool switchesOn = needs.Scheduled || needs.AutoChanges;
            if (Locked(ki))
            {
                bool wasOn = switchesOn;
                SwitchesOff();
                ShowKi();
                return !wasOn;
            }
            if (!switchesOn || needs.ProviderId.Length == 0 || _draft.PreauthCovers(ki)) return true;
            bool ok = await AuthorizeAsync();
            if (!ok) SwitchesOff();
            ShowKi();
            return ok;
        }

        /// <summary>Vorautorisierung erfragen; bestätigt und gespeichert (Zustimmung im Tor) steht sie im Entwurf – gespeichert wird sie mit dem Job.</summary>
        async Task<bool> AuthorizeAsync()
        {
            if (_host?.Ki is not { } ki || Owner() is not { } owner) return false;
            SetBusy(true);
            try
            {
                string? failed = null;
                JobPreauth? p = await PreauthDialog.AskAsync(owner, _draft, ki, m => failed = m);
                if (p == null)
                {
                    if (failed != null) ShowStatus(failed, error: true);
                    return false;
                }
                _draft.Preauth = p;
                if (_oldName == null) _consentForNewJob = true;
                ShowStatus(_oldName == null || Dirty ? L.T("Erlaubnis erteilt – sie gilt mit dem Speichern.") : L.T("Erlaubnis erteilt."), error: false);
                return true;
            }
            finally { SetBusy(false); }
        }

        /// <summary>
        /// „Erlaubnis entziehen“: sofort und ohne Rückfrage (es wird nur weniger erlaubt) – Vorautorisierung weg, Zeitplan, „Beim Öffnen prüfen“
        /// und Automatik aus, im Entwurf und in der gespeicherten Job-Datei (nur diese Felder, <see cref="JobStore.Update"/>), Zustimmung des Jobs
        /// im Tor zurückgenommen; danach folgt der Autostart. Im Hintergrund.
        /// </summary>
        async Task RevokeAsync()
        {
            if (_host is not { } host || _readOnly) return;
            await _preauthChain;
            if (_busy > 0 || IsClosed) return;
            SetBusy(true);
            try
            {
                _draft.Preauth = null;
                SwitchesOff();
                ShowKi();
                Guid id = _draft.Id;
                string jobId = id.ToString(@"N");
                bool stored = _oldName != null;
                JobStore store = host.Jobs;
                KiGate? gate = host.Ki?.Gate;
                (bool Updated, string? Error) r = await Task.Run(() =>
                {
                    bool updated = false;
                    try
                    {
                        if (stored)
                            updated = store.Update(id, j =>
                            {
                                if (j is not InboxJob x) return false;
                                x.Preauth = null;
                                Off(x);
                                return true;
                            });
                        gate?.Revoke(KiFeature.Inbox, jobId);
                        return (updated, (string?)null);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        return (updated, e.Message);
                    }
                });
                if (r.Updated && _baseline != null)
                {
                    // der gespeicherte Stand hat sich geändert: ungespeichert bleibt nur, was sonst noch geändert ist
                    _baseline.Preauth = null;
                    Off(_baseline);
                    Saved = _baseline.Clone();
                    _clean = Snapshot(_baseline);
                }
                _consentForNewJob = false;
                ShowStatus(r.Error != null
                    ? L.F("Die Erlaubnis ließ sich nicht ganz entziehen: {0} – Zeitplan und automatisches Ablegen sind im Fenster aus; bitte speichern.", r.Error)
                    : L.T("Erlaubnis entzogen: Zeitplan, „Beim Öffnen prüfen“ und automatisches Ablegen sind aus."), r.Error != null);
                await host.ApplyAutostartAsync();
            }
            finally { SetBusy(false); }
        }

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
