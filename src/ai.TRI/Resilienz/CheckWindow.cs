using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Resilienz;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Aitri.Views
{
    /// <summary>Was das Prüffenster von ai.TRI braucht: In Dateien zeigen, Begriffe aus Benennung, KI, Rückgängig, gemeldete Änderungen.</summary>
    public interface ICheckHost
    {
        Task ShowInFilesAsync(string dir, string name);

        /// <summary>Die Begriffe aus Einstellungen → Benennung (Langform, Kurzform); beim ersten Aufruf ergänzt um die Werksliste.</summary>
        Task<IReadOnlyList<KeyValuePair<string, string>>> TermsAsync();

        /// <summary>Der Weg zur KI (Zustimmung, Limit); null = ohne. Für „KI beim Kürzen“ (Hintergrund, ohne Dialog).</summary>
        KiService? Ki { get; }

        /// <summary>Ist die KI-Funktion eingerichtet? Aus dem Zwischenspeicher der Oberfläche (<see cref="KiUi.IsAvailable"/>), ohne Dateizugriff; UI-Thread.</summary>
        bool KiAvailable(KiFeature f);

        /// <summary>
        /// Sendet über die gemeinsame KI-Oberfläche (<see cref="KiUi.SendAsync"/>: Zustimmungsdialog, Wartehinweis, Meldungen). Null: nicht gesendet,
        /// abgebrochen oder gescheitert – eine Meldung ist dann schon gezeigt und geht auch an <paramref name="failed"/> (bei Abbruch und
        /// abgelehnter Zustimmung keine). <paramref name="owner"/>: die Rückfrage modal zu diesem Fenster (sonst zum Hauptfenster); fällt
        /// <paramref name="ct"/>, schließt sie als Abbrechen. UI-Thread.
        /// </summary>
        Task<KiResult?> SendKiAsync(KiRequest r, CancellationToken ct, Action<string>? failed = null, Window? owner = null);

        /// <summary>Rückgängig-Journal; null = nichts aufzeichnen.</summary>
        UndoJournal? Undo { get; }

        IFileSystem Fs { get; }

        /// <summary>Pfade, die das Prüffenster geändert hat (Listen-Tabs führen sie nach).</summary>
        void Changed(IReadOnlyList<PathChange> changes);

        /// <summary>Die Tastenbelegung des Hauptfensters (Endgültig löschen, Pfad kopieren, Kontextmenü wie dort).</summary>
        KeyMap Keys { get; }

        /// <summary>
        /// Endgültig löschen wie im Hauptfenster: <see cref="DeleteJob"/> (permanent) in die Warteschlange, die Rückfrage hat das Prüffenster
        /// schon gestellt. Liefert den Auftrag; null = keine Warteschlange.
        /// </summary>
        Job? DeletePermanent(IReadOnlyList<string> paths);
    }

    /// <summary>
    /// „Resilienz › Prüfen“ (früher CSS ArchiveManager, Plan U3): prüft die im Dateimanager gewählten Ordner und Dateien auf
    /// Archivtauglichkeit. Oben die Archivziele (OneDrive/SharePoint, Dropbox, …; Hinweis je Ziel als Tooltip) – sie setzen die Grenzwerte,
    /// die sich von Hand verschärfen oder lockern lassen; „Ablage unter“ zählt den Zielpfad im Archiv mit. „Prüfen“ liest im Hintergrund
    /// (abbrechbar), danach die Befunde mit Filter nach Kategorie, „In Dateien zeigen“ und CSV-Export. Teil 2: „Bereinigen“ verschiebt Datenmüll in
    /// die Quarantäne, „Namen reparieren“, „Namen kürzen“ und „Pfade kürzen“ zeigen Vorschläge (<see cref="ProposalsWindow"/>; Kürzen mit den
    /// Begriffen aus Benennung, auf Wunsch mit KI) – jede Änderung steht danach im Rückgängig-Verlauf, danach wird neu geprüft. Ziele und
    /// Grenzwerte merkt sich resilienz.ini.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed partial class CheckWindow : Window
    {
        const string Widths = @"30,150,220,*,320";   // Kästchen, Kategorie, Problem, Pfad, Detail
        const string KeyTargets = "Pruefen.Ziele", KeyLimits = "Pruefen.Grenzen", KeyPrefix = "Pruefen.Ablage", KeyKi = "Pruefen.KI";

        readonly ICheckHost _host;
        readonly TextBlock _what = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        readonly List<(ArchiveTargetInfo Info, CheckBox Box)> _targets = new();
        readonly NumericUpDown _maxPath = Number(20, 32767), _maxName = Number(8, 255), _maxSize = Number(1, 1 << 20), _maxDepth = Number(1, 1000), _maxItems = Number(10, 1_000_000);
        readonly TextBox _prefix = new() { Width = 320, PlaceholderText = L.T("z. B. Firma/Archiv/2026/") };
        readonly TextBlock _derived = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Classes = { "muted" } };
        readonly Button _runButton = new() { Content = L.T("_Prüfen") };
        readonly Button _cancelButton = new() { Content = L.T("Ab_brechen"), IsEnabled = false };
        readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18, FontWeight = FontWeight.SemiBold };
        readonly ComboBox _catBox = new() { MinWidth = 240 };
        readonly ListBox _list = new();
        readonly CheckBox _all = new() { MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };   // Kopfzeile: alle/keinen
        readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 36 };
        readonly Button _showButton = new() { Content = L.T("In _Dateien zeigen") };
        readonly Button _exportButton = new() { Content = L.T("Als _CSV …") };
        readonly Button _cleanButton = new();   // Beschriftung mit Zahl: UpdateButtons
        readonly Button _deleteButton = new();   // Beschriftung mit Zahl: UpdateButtons
        readonly Button _repairButton = new();   // Beschriftung mit Zahl: UpdateButtons
        readonly Button _namesButton = new();   // Beschriftung mit Zahl: UpdateButtons
        readonly Button _pathsButton = new();   // Beschriftung mit Zahl: UpdateButtons
        readonly CheckBox _kiBox = new() { Content = L.T("K_I beim Kürzen") };
        readonly Button _moreButton = new() { Content = L.T("_Weitere Prüfungen ▾") };
        readonly MenuItem _hintsItem = new();   // „KI-Aufräum-Hinweise …“ unter „Weitere Prüfungen“; verfügbar nach UpdateKi
        readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
        readonly DispatcherTimer _reeval = new() { Interval = TimeSpan.FromMilliseconds(500) };
        IReadOnlyList<string> _paths = [];
        CheckResult? _result;
        IReadOnlyList<Rec> _shown = [];
        Progress? _progress;
        bool _loading;
        string? _lastAction;
        bool _lastActionError;
        ContextMenu? _menu;
        bool _closed;
        Job? _job;   // Endgültig löschen läuft in der Warteschlange des Hauptfensters
        bool _reopen;   // neue Auswahl kam, während das Fenster beschäftigt war: danach von selbst prüfen
        IReadOnlyList<string>? _started;   // die Auswahl, für die zuletzt ein Einlesen begonnen hat

        const string ContextMenuCommand = @"app.contextMenu", DeleteCommand = @"file.deletePermanent", CopyPathCommand = @"nav.copyPath";

        public CheckWindow(IReadOnlyList<string> paths, ICheckHost host, bool autoCheck = true)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            Title = L.T("Prüfen (Archivtauglichkeit)");
            Width = 1200;
            Height = 760;
            MinWidth = 760;
            MinHeight = 460;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;

            // Archivziele
            var targets = new WrapPanel();
            foreach (ArchiveTargetInfo t in ArchiveTargets.All)
            {
                var box = new CheckBox { Content = L.T(t.Name), Margin = new Thickness(0, 0, 16, 0) };
                ToolTip.SetTip(box, L.T(t.Hint));
                box.IsCheckedChanged += (_, _) => TargetsChanged();
                _targets.Add((t, box));
                targets.Children.Add(box);
            }
            var targetRow = Row(L.T("Archivziel:"), targets);

            // Grenzwerte
            _maxItems.Width = 132;
            var limits = new WrapPanel();
            AddLimit(limits, L.T("Pfad (Zeichen)"), _maxPath, L.T("Längster erlaubter Pfad im Archiv, ab dem geprüften Ordner gezählt, einschließlich „Ablage unter“."));
            AddLimit(limits, L.T("Name (Zeichen)"), _maxName, L.T("Längere Datei- und Ordnernamen (ohne Endung) gelten als überlang."));
            AddLimit(limits, L.T("Datei (GB)"), _maxSize, L.T("Größte erlaubte Datei."));
            AddLimit(limits, L.T("Ebenen"), _maxDepth, L.T("Tiefste erlaubte Ordnerebene unter dem geprüften Ordner."));
            AddLimit(limits, L.T("Elemente je Ordner"), _maxItems, L.T("Mehr Einträge in einem Ordner ergeben einen Befund."));
            var prefixLabel = new Label { Content = L.T("_Ablage unter"), Target = _prefix, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0) };
            ToolTip.SetTip(_prefix, L.T("Pfad, unter dem der Ordner im Archiv liegen wird – seine Länge zählt zur Pfadgrenze mit."));
            var prefixRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            prefixRow.Children.Add(prefixLabel);
            prefixRow.Children.Add(_prefix);
            _prefix.TextChanged += (_, _) => { Remember(); ScheduleReevaluate(); };

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
            buttons.Children.Add(_runButton);
            buttons.Children.Add(_cancelButton);
            buttons.Children.Add(new Border { Width = 16 });
            buttons.Children.Add(_moreButton);
            var more = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
            more.Items.Add(MoreItem(L.T("Geschützte oder beschädigte Dateien finden"), ContentAsync,
                L.T("Liest den Anfang (bei PDF auch das Ende) jeder Datei und meldet, was sich später im Archiv nicht mehr öffnen lässt: Kennwort, verschlüsselte PDFs, beschädigte Dateien, Inhalt passt nicht zur Endung. Ändert nichts.")));
            more.Items.Add(MoreItem(L.T("Inhaltlich gleiche Dateien finden"), () => OtherAsync("Suche inhaltlich gleiche Dateien …", CheckProof.Duplicates),
                L.T("Findet Dateien mit genau gleichem Inhalt – unabhängig von Name, Datum und Ordner (Größe, Anfang und Ende, zuletzt SHA-256). „Bereinigen“ verschiebt danach die überzähligen Kopien in die Quarantäne; je Gruppe bleibt immer eine.")));
            more.Items.Add(MoreItem(L.T("Verweise auf Dateien auflisten"), () => OtherAsync("Lese Verweise …", CheckProof.References),
                L.T("Listet Excel-Verknüpfungen, Hyperlinks und Verknüpfungsdateien (.lnk, .url) auf: Verweise ins Leere, auf Dateien im Ordner (brechen beim Umbenennen) und aus dem Ordner heraus (funktionieren am Archivziel vermutlich nicht). Ändert nichts.")));
            more.Items.Add(new Separator());
            more.Items.Add(MoreItem(L.T("Prüfsummenliste erstellen …"), ManifestAsync,
                L.T("Nachweis, dass das Archiv vollständig und unverändert ist: speichert für jede Datei die SHA-256-Prüfsumme (Format „Prüfsumme *Pfad“, lesbar auch mit 7-Zip und sha256sum).")));
            more.Items.Add(MoreItem(L.T("Mit Prüfsummenliste vergleichen …"), VerifyAsync,
                L.T("Vergleicht die Auswahl mit einer früher erstellten Prüfsummenliste – etwa die Kopie am Archivziel: fehlende, veränderte und neu hinzugekommene Dateien. Ändert nichts.")));
            more.Items.Add(new Separator());
            _hintsItem.Header = L.T("KI-_Aufräum-Hinweise …");
            _hintsItem.Click += (_, _) => Run(HintsAsync);
            ToolTip.SetShowOnDisabled(_hintsItem, true);
            more.Items.Add(_hintsItem);
            more.Opening += (_, _) => UpdateKi();   // eingerichtet oder nicht: kann sich geändert haben, seit das Fenster offen ist
            _moreButton.Flyout = more;
            _runButton.Click += (_, _) => Run(CheckAsync);
            _cancelButton.Click += (_, _) => { if (_progress != null) _progress.Cancel = true; };

            var head = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(_what);
            head.Children.Add(targetRow);
            head.Children.Add(limits);
            head.Children.Add(prefixRow);
            head.Children.Add(_derived);
            head.Children.Add(buttons);
            head.Children.Add(_status);
            var filter = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            filter.Children.Add(new Label { Content = L.T("_Kategorie"), Target = _catBox, VerticalAlignment = VerticalAlignment.Center });
            filter.Children.Add(_catBox);
            head.Children.Add(filter);
            DockPanel.SetDock(head, Dock.Top);

            var hint = new TextBlock
            {
                Text = L.F("Mehrere Befunde wählen: Kästchen anklicken, Leertaste, Strg+Klick, Umschalt+Klick, Strg+A; nicht benachbarte auch mit der Tastatur: Strg+Pfeil und Leertaste; das Kästchen in der Kopfzeile markiert alle bzw. keinen. Alle Aktionen wirken auf die gewählten Befunde – ist nichts gewählt, auf alle angezeigten (Endgültig löschen nur auf markierte); die Zahl steht auf dem Knopf. Bereinigen verschiebt in die Quarantäne; Änderungen lassen sich im Hauptfenster über Rückgängig zurücknehmen, endgültiges Löschen nicht. Enter: in Dateien zeigen · {0}: Menü · F5: neu prüfen · Esc: schließen",
                    KeyDisplay.First(host.Keys, ContextMenuCommand) ?? "–"),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), Classes = { "muted" },
            };
            DockPanel.SetDock(hint, Dock.Bottom);
            // bricht um, statt bei schmalem Fenster (oder langen Zahlen auf den Knöpfen) rechts abzuschneiden
            var bottom = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Margin = new Thickness(0, 6, 0, 0) };
            bottom.Children.Add(_showButton);
            bottom.Children.Add(_exportButton);
            bottom.Children.Add(new Border { Width = 16 });
            foreach (Button x in new[] { _cleanButton, _deleteButton, _repairButton, _namesButton, _pathsButton })
            {
                ToolTip.SetShowOnDisabled(x, true);
                bottom.Children.Add(x);
            }
            _deleteButton.Classes.Add(@"danger");
            _kiBox.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetShowOnDisabled(_kiBox, true);
            bottom.Children.Add(_kiBox);
            _cleanButton.Click += (_, _) => { var s = Scope; Run(() => CleanAsync(s.Recs, s.Picked)); };
            _deleteButton.Click += (_, _) => Run(() => DeletePermanentAsync(Picked));
            _repairButton.Click += (_, _) => { var s = Scope; Run(() => RenameAsync(CheckFix.Repair, s.Recs, s.Picked)); };
            _namesButton.Click += (_, _) => { var s = Scope; Run(() => RenameAsync(CheckFix.ShortNames, s.Recs, s.Picked)); };
            _pathsButton.Click += (_, _) => { var s = Scope; Run(() => RenameAsync(CheckFix.ShortPaths, s.Recs, s.Picked)); };
            _kiBox.IsCheckedChanged += (_, _) => Remember();
            DockPanel.SetDock(bottom, Dock.Bottom);
            var detail = new Border { Child = _detail, Padding = new Thickness(6), Margin = new Thickness(0, 6, 0, 0), BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray };
            DockPanel.SetDock(detail, Dock.Bottom);

            AutomationProperties.SetName(_list, L.T("Befunde"));
            AutomationProperties.SetName(_catBox, L.T("Kategorie"));
            _catBox.SelectionChanged += (_, _) => { if (!_fillingCats) ShowList(); };
            // wie im Explorer: Strg+Klick, Umschalt+Klick, Strg+A, Umschalt+Pfeil wählen mehrere; Rechtsklick auf eine gewählte Zeile
            // behält die Auswahl, auf eine andere wählt nur sie. Das Kästchen je Zeile ist dieselbe Markierung (angekreuzt = gewählt);
            // ein Klick darauf (oder die Leertaste) ändert nur diese Zeile.
            _list.SelectionMode = SelectionMode.Multiple;
            // virtualisiert: Zeilen (mit Kästchen) gibt es nur für den sichtbaren Teil, auch bei Tausenden Befunden
            _list.ItemTemplate = new FuncDataTemplate<Rec>((_, _) => new FindingRow(Toggle), supportsRecycling: true);
            _list.ContainerPrepared += (_, e) =>
            {
                if (e.Index >= 0 && e.Index < _shown.Count) AutomationProperties.SetName(e.Container, RowName(_shown[e.Index]));
            };
            _list.SelectionChanged += (_, _) => ShowDetail();
            _list.ContextRequested += OnContextRequested;
            _list.DoubleTapped += (_, e) =>
            {
                if (e.Source is Visual v && (v is CheckBox || v.FindAncestorOfType<CheckBox>() != null)) return;   // schnelles Ankreuzen
                Run(() => ShowInFilesAsync(Current));
            };
            _showButton.Click += (_, _) => Run(() => ShowInFilesAsync(Current));
            _exportButton.Click += (_, _) => Run(ExportAsync);

            var columns = new Grid { ColumnDefinitions = new ColumnDefinitions(Widths), Margin = new Thickness(12, 4, 0, 2) };
            AutomationProperties.SetName(_all, L.T("Alle Befunde markieren"));
            ToolTip.SetTip(_all, L.T("Alle angezeigten Befunde markieren bzw. keinen"));
            _all.IsEnabled = false;
            _all.Click += (_, _) => ToggleAll();
            columns.Children.Add(_all);
            string[] titles = { L.T("Kategorie"), L.T("Problem"), L.T("Pfad"), L.T("Detail") };
            for (int i = 0; i < titles.Length; i++)
            {
                var tb = new TextBlock { Text = titles[i], FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(tb, i + 1);
                columns.Children.Add(tb);
            }
            DockPanel.SetDock(columns, Dock.Top);

            var root = new DockPanel { Margin = new Thickness(10) };
            root.Children.Add(head);
            root.Children.Add(columns);
            root.Children.Add(hint);
            root.Children.Add(bottom);
            root.Children.Add(detail);
            root.Children.Add(_list);
            Content = root;

            _timer.Tick += (_, _) => { if (_progress is { Text.Length: > 0 } p) _status.Text = p.Text; };   // leer: noch kein Fortschritt (z. B. Dateiauswahl offen)
            _reeval.Tick += (_, _) => { _reeval.Stop(); Run(ReevaluateAsync); };
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            Opened += (_, _) => _runButton.Focus(NavigationMethod.Tab);
            Closed += (_, _) => { _closed = true; _menu?.Close(); if (_progress != null) _progress.Cancel = true; _timer.Stop(); _reeval.Stop(); };

            LoadRemembered();
            SetPaths(paths, autoCheck);
        }

        // ---- für Tests ----
        internal bool Busy => _progress != null;
        internal CheckResult? Result => _result;
        internal IReadOnlyList<Rec> Shown => _shown;
        internal string Status => _status.Text ?? "";
        /// <summary>Nur für Tests: die Statuszeile selbst (um jeden Wechsel ihres Textes mitzuschreiben).</summary>
        internal TextBlock StatusBlock => _status;
        internal Func<Task<string?>>? PickExport { get; set; }
        internal Func<Task<string?>>? PickManifestSave { get; set; }
        internal Func<Task<string?>>? PickManifestOpen { get; set; }

        /// <summary>Ist der Pfad ein Ordner? Fragt das Dateisystem (nur im Hintergrund); für Tests ersetzbar.</summary>
        internal static Func<string, bool> DirExists = Directory.Exists;
        internal Task OpenForTestAsync() => OpenAsync();
        internal Task ReevaluateForTestAsync() => ReevaluateAsync();
        internal Task CheckForTestAsync() => CheckAsync();
        internal void ShowResultForTest(CheckResult r) => ShowResult(r);
        internal ListBox FindingList => _list;
        internal ComboBox CategoryBox => _catBox;
        internal CheckBox HeaderCheck => _all;
        internal Button CleanButton => _cleanButton;
        internal Button DeleteButton => _deleteButton;
        internal Button RepairButton => _repairButton;
        internal Button NamesButton => _namesButton;
        internal Button PathsButton => _pathsButton;
        internal Button MoreButton => _moreButton;
        internal Button ShowButton => _showButton;
        internal CheckBox KiBox => _kiBox;
        internal MenuItem HintsItem => _hintsItem;
        /// <summary>Die Punkte von „Weitere Prüfungen“ (ohne Trennlinien).</summary>
        internal IReadOnlyList<MenuItem> MoreItems => ((MenuFlyout)_moreButton.Flyout!).Items.OfType<MenuItem>().ToList();
        /// <summary>Das Rechtsklickmenü der Befunde, solange es offen ist.</summary>
        internal ContextMenu? OpenMenu => _menu is { IsOpen: true } m ? m : null;

        /// <summary>Neue Auswahl aus dem Dateimanager (auch für ein schon offenes Fenster): alte Befunde verwerfen, gleich neu prüfen.</summary>
        public void SetPaths(IReadOnlyList<string> paths) => SetPaths(paths, check: true);

        void SetPaths(IReadOnlyList<string> paths, bool check)
        {
            if (_progress != null) _progress.Cancel = true;
            _paths = paths.ToList();
            _what.Text = _paths.Count == 1 ? L.F("Geprüft wird: {0}", _paths[0]) : L.F("Geprüft werden {0} Einträge: {1}", _paths.Count, string.Join(" · ", _paths.Take(4).Select(Path.GetFileName)) + (_paths.Count > 4 ? " …" : ""));
            ToolTip.SetTip(_what, string.Join("\n", _paths));
            _result = null;
            ShowCategories();
            if (check) Dispatcher.UIThread.Post(() => Run(OpenAsync), DispatcherPriority.Background);
        }

        static NumericUpDown Number(int min, int max) => new() { Minimum = min, Maximum = max, Increment = 1, FormatString = "0", Width = 112 };

        static Control Row(string label, Control content)
        {
            var g = new DockPanel();
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            DockPanel.SetDock(l, Dock.Left);
            g.Children.Add(l);
            g.Children.Add(content);
            return g;
        }

        void AddLimit(Panel panel, string label, NumericUpDown box, string tip)
        {
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            ToolTip.SetTip(l, tip);
            ToolTip.SetTip(box, tip);
            AutomationProperties.SetName(box, label);
            box.Margin = new Thickness(0, 0, 16, 4);
            box.ValueChanged += (_, _) => { Remember(); ShowDerived(); ScheduleReevaluate(); };
            panel.Children.Add(l);
            panel.Children.Add(box);
        }

        ArchiveTarget On => _targets.Where(t => t.Box.IsChecked == true).Aggregate(ArchiveTarget.None, (a, t) => a | t.Info.Target);

        static int Val(NumericUpDown box) => (int)(box.Value ?? box.Minimum);

        /// <summary>Ziele geändert: Pfad, Größe und Ebenen folgen den Zielen (die strengste Grenze); Name und Elemente bleiben.</summary>
        void TargetsChanged()
        {
            if (_loading) return;
            ArchiveTarget on = On;
            _loading = true;
            _maxPath.Value = ArchiveTargets.MaxPath(on).Value;
            _maxSize.Value = ArchiveTargets.MaxSizeGb(on).Value;
            _maxDepth.Value = ArchiveTargets.MaxDepth(on).Value;
            _loading = false;
            Remember();
            ShowDerived();
            ScheduleReevaluate();
        }

        void ShowDerived()
        {
            ArchiveTarget on = On;
            string From(DerivedLimit d) => d.From.Count == 0 ? L.T("Vorgabe") : string.Join(", ", d.From.Select(t => L.T(ArchiveTargets.All.First(i => i.Target == t).Name)));
            DerivedLimit p = ArchiveTargets.MaxPath(on), s = ArchiveTargets.MaxSizeGb(on), d = ArchiveTargets.MaxDepth(on);
            var parts = new List<string>
            {
                L.F("Pfad {0} ({1})", p.Value, From(p)), L.F("Datei {0} GB ({1})", s.Value, From(s)), L.F("Ebenen {0} ({1})", d.Value, From(d)),
            };
            if ((on & (ArchiveTarget.MacOs | ArchiveTarget.Linux)) != 0) parts.Add(L.T("Namen über 255 Bytes"));
            if ((on & ArchiveTarget.ICloud) != 0) parts.Add(L.T("Namen mit Punkt am Anfang"));
            _derived.Text = L.F("Aus den Archivzielen: {0}", string.Join(" · ", parts));
        }

        void LoadRemembered()
        {
            _loading = true;
            ArchiveTarget on = int.TryParse(Resilienz.Settings.Get(KeyTargets, ""), out int bits) ? (ArchiveTarget)bits : ArchiveTargets.Default;
            foreach ((ArchiveTargetInfo info, CheckBox box) in _targets) box.IsChecked = (on & info.Target) != 0;
            string[] v = Resilienz.Settings.Get(KeyLimits, "").Split('|');
            int At(int i, int fallback) => i < v.Length && int.TryParse(v[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;
            _maxPath.Value = Math.Clamp(At(0, ArchiveTargets.MaxPath(on).Value), 20, 32767);
            _maxName.Value = Math.Clamp(At(1, ArchiveTargets.DefaultMaxName), 8, 255);
            _maxSize.Value = Math.Clamp(At(2, ArchiveTargets.MaxSizeGb(on).Value), 1, 1 << 20);
            _maxDepth.Value = Math.Clamp(At(3, ArchiveTargets.MaxDepth(on).Value), 1, 1000);
            _maxItems.Value = Math.Clamp(At(4, ArchiveTargets.DefaultMaxItems), 10, 1_000_000);
            _prefix.Text = Resilienz.Settings.Get(KeyPrefix, "");
            _kiBox.IsChecked = Resilienz.Settings.GetBool(KeyKi, false);
            _loading = false;
            ShowDerived();
        }

        void Remember()
        {
            if (_loading || Resilienz.Settings.ReadOnly) return;
            Resilienz.Settings.Set(KeyTargets, ((int)On).ToString(CultureInfo.InvariantCulture));
            Resilienz.Settings.Set(KeyLimits, string.Join("|", new[] { _maxPath, _maxName, _maxSize, _maxDepth, _maxItems }.Select(x => Val(x).ToString(CultureInfo.InvariantCulture))));
            Resilienz.Settings.Set(KeyPrefix, _prefix.Text ?? "");
            Resilienz.Settings.Set(KeyKi, _kiBox.IsChecked == true);
            // Schreiben im Hintergrund (Anti-Freeze): Save sperrt selbst und schreibt immer den neuesten Stand
            _ = Task.Run(Resilienz.Settings.Save);
        }

        Options OptionsFor(string root)
        {
            Options o = ArchiveTargets.Options(root, On, Val(_maxPath), Val(_maxName), Val(_maxItems), Val(_maxDepth), Val(_maxSize));
            string prefix = (_prefix.Text ?? "").Trim();
            o.PrefixLen = prefix.Length + (prefix.Length > 0 && !prefix.EndsWith('/') && !prefix.EndsWith('\\') ? 1 : 0);
            return o;
        }

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            bool inList = e.Source is Visual v && (ReferenceEquals(v, _list) || v.GetVisualAncestors().Contains(_list));
            if (e.KeyModifiers == KeyModifiers.None)
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    if (_progress != null) _progress.Cancel = true;
                    else Close();
                    return;
                }
                if (e.Key == Key.F5) { e.Handled = true; Run(CheckAsync); return; }
                if (e.Key == Key.Enter && inList) { e.Handled = true; Run(() => ShowInFilesAsync(Current)); return; }
                // Leertaste: das Kästchen der Zeile mit dem Tastaturfokus an bzw. ab, die übrigen Markierungen bleiben
                if (e.Key == Key.Space && inList) { e.Handled = true; ToggleFocused(e.Source as Visual); return; }
            }
            // in der Befundliste die Tasten des Hauptfensters: Kontextmenü, Endgültig löschen, Pfad kopieren
            if (!inList || AvaloniaKeys.ToChord(e) is not { } chord) return;
            KeyMap keys = _host.Keys;
            if (keys.Effective(ContextMenuCommand).Contains(chord)) { e.Handled = true; ShowMenu(atCursor: true); }
            else if (keys.Effective(DeleteCommand).Contains(chord)) { e.Handled = true; Run(() => DeletePermanentAsync(Picked)); }
            else if (keys.Effective(CopyPathCommand).Contains(chord)) { e.Handled = true; Run(() => CopyPathsAsync(Scope.Recs)); }
        }

        /// <summary>Rechtsklick (oder die Kontextmenü-Taste, von Avalonia gemeldet): das Menü der gewählten Befunde.</summary>
        void OnContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            e.Handled = true;
            if (OpenMenu != null) return;
            ShowMenu(atCursor: !e.TryGetPosition(_list, out _));
        }

        /// <summary>
        /// Das Rechtsklickmenü der gewählten Befunde (bzw. der Cursorzeile): In Dateien zeigen, Pfad kopieren | Bereinigen, Endgültig löschen |
        /// Namen reparieren, Namen kürzen, Pfade kürzen – verfügbar nach denselben Regeln wie die Knöpfe, aber immer nur für die gewählten.
        /// Festgehalten wird, worauf es beim Öffnen wirkt; ist bis zum Klick neu geprüft worden, geschieht nichts (Hinweis).
        /// </summary>
        void ShowMenu(bool atCursor)
        {
            IReadOnlyList<Rec> picked = Picked;
            if (picked.Count == 0) return;
            _menu?.Close();
            CheckResult? result = _result;
            Rec? cur = CurrentOf(picked);
            KeyMap keys = _host.Keys;
            string? busy = Idle ? null : BusyReason;
            int[] counts = CheckActions.Counts(picked, marked: true);
            string? Fix(CheckFix fix) => busy ?? (counts[(int)fix] > 0 ? null : NothingFor(fix));
            Action Guarded(Func<Task> action) => () =>
            {
                if (!ReferenceEquals(result, _result)) { ShowStatus(L.T("Die Befunde wurden inzwischen neu geprüft – bitte erneut wählen."), error: true); return; }
                Run(action);
            };
            var actions = new MenuAction?[]
            {
                new(@"check.show", L.T("In Dateien zeigen"), new KeyChord(Mods.None, @"Enter").Display(KeyDisplay.Mac), null, Guarded(() => ShowInFilesAsync(cur))),
                new(@"check.copyPath", L.T("Pfad kopieren"), KeyDisplay.First(keys, CopyPathCommand), null, Guarded(() => CopyPathsAsync(picked))),
                null,
                new(@"check.clean", L.T("Bereinigen …"), null, Fix(CheckFix.Clean), Guarded(() => CleanAsync(picked, true))),
                new(@"check.deletePermanent", L.T("Endgültig löschen …"), KeyDisplay.First(keys, DeleteCommand), busy ?? DeleteBlocked(picked, Deletable(picked).Count),
                    Guarded(() => DeletePermanentAsync(picked))),
                null,
                new(@"check.repair", L.T("Namen reparieren …"), null, Fix(CheckFix.Repair), Guarded(() => RenameAsync(CheckFix.Repair, picked, true))),
                new(@"check.shortNames", L.T("Namen kürzen …"), null, Fix(CheckFix.ShortNames), Guarded(() => RenameAsync(CheckFix.ShortNames, picked, true))),
                new(@"check.shortPaths", L.T("Pfade kürzen …"), null, Fix(CheckFix.ShortPaths), Guarded(() => RenameAsync(CheckFix.ShortPaths, picked, true))),
            };
            string title = picked.Count == 1 ? Format.Shorten(picked[0].Name) : L.F("{0} markierte Elemente", picked.Count);
            ContextMenu menu = CommandMenu.Build(title, actions);
            if (atCursor)
            {
                // per Tastatur: unter der Cursorzeile, nicht am Mauszeiger
                int at = cur != null ? _shown.ToList().IndexOf(cur) : -1;
                Control? row = at >= 0 ? _list.ContainerFromIndex(at) : null;
                menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
                menu.PlacementRect = row?.TranslatePoint(new Point(0, 0), _list) is { } p ? new Rect(p, row.Bounds.Size) : new Rect(0, 0, 1, 1);
                // wie im Hauptfenster: das Loslassen der Taste, die das Menü geöffnet hat, schließt es nicht gleich wieder
                bool first = true;
                menu.AddHandler(KeyDownEvent, (_, _) => first = false, RoutingStrategies.Tunnel, handledEventsToo: true);
                menu.AddHandler(KeyUpEvent, (_, k) =>
                {
                    if (first && k.Key is Key.Apps or Key.F10) k.Handled = true;
                    first = false;
                }, RoutingStrategies.Tunnel);
            }
            _menu = menu;
            menu.Open(_list);
        }

        bool Idle => _progress == null && _job == null;

        static string NothingMarked => L.T("Erst Befunde markieren – endgültig gelöscht wird nur, was markiert ist.");

        static string HintsOnlyMarked => L.T("KI-Hinweise werden nur bereinigt, wenn sie markiert sind.");

        static string HintsNeverPermanent => L.T("KI-Hinweise lassen sich nur bereinigen (Quarantäne), nicht endgültig löschen.");

        /// <summary>Was „Endgültig löschen“ von den markierten Befunden nimmt: alle außer KI-Hinweisen.</summary>
        static IReadOnlyList<Rec> Deletable(IReadOnlyList<Rec> picked) => picked.Any(x => x.Cat == C.KiHint) ? picked.Where(x => x.Cat != C.KiHint).ToList() : picked;

        /// <summary>Warum „Endgültig löschen“ für die markierten Befunde nicht geht (null = geht).</summary>
        static string? DeleteBlocked(IReadOnlyList<Rec> picked, int deletable) => picked.Count == 0 ? NothingMarked : deletable == 0 ? HintsNeverPermanent : null;

        static string BusyReason => L.T("Erst wenn der laufende Vorgang fertig ist.");

        static string NothingFor(CheckFix fix) => L.F("Unter den angezeigten bzw. gewählten Befunden ist nichts für „{0}“.", fix switch
        {
            CheckFix.Clean => L.T("Bereinigen"),
            CheckFix.Repair => L.T("Namen reparieren"),
            CheckFix.ShortNames => L.T("Namen kürzen"),
            _ => L.T("Pfade kürzen"),
        });

        async void Run(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: das Fenster bleibt bedienbar
                ShowStatus(e.Message, error: true);
            }
        }

        /// <summary>
        /// Hält das Fenster beschäftigt, solange <paramref name="work"/> läuft – ab dem Start der Aktion, auch während sie noch auf die Auswahl
        /// wartet (Netzlaufwerk): <see cref="Idle"/> ist falsch, alle Knöpfe und Menüpunkte sind gesperrt, „Abbrechen“ und Esc setzen
        /// <see cref="Progress.Cancel"/>. <paramref name="text"/> (null: Statuszeile bleibt) steht in der Statuszeile, bis die Arbeit eigenen
        /// Fortschritt meldet. Null: schon beschäftigt, sonst das Ergebnis von <paramref name="work"/>.
        /// </summary>
        async Task<T?> HoldAsync<T>(string? text, Func<Progress, Task<T?>> work) where T : class
        {
            if (_closed || !Idle) return null;
            var p = new Progress();
            if (text != null)
            {
                p.Text = L.T(text);
                ShowStatus(p.Text, error: false);
            }
            _progress = p;
            UpdateButtons();
            _timer.Start();
            try
            {
                return await work(p);
            }
            finally
            {
                _timer.Stop();
                _progress = null;
                UpdateButtons();
                // eine neue Auswahl, die währenddessen kam und noch nicht eingelesen wird, jetzt prüfen
                if (_reopen && !_closed)
                {
                    _reopen = false;
                    Dispatcher.UIThread.Post(() => { if (!ReferenceEquals(_started, _paths)) Run(OpenAsync); }, DispatcherPriority.Background);
                }
                // check.kiHints: die Hinweise, sobald die Auswahl eingelesen ist (eine neue Auswahl wird vorher noch eingelesen)
                if (_hintsPending && !_closed) Dispatcher.UIThread.Post(StartPendingHints, DispatcherPriority.Background);
            }
        }

        async Task CheckAsync()
        {
            if (_paths.Count == 0) return;
            IReadOnlyList<string> paths = _paths;
            List<Rec> hints = HintsToKeep(paths);
            CheckResult? r = await HoldAsync("Lese ein …", async p =>
            {
                _started = paths;
                return await OptionsMapAsync(paths, p) is { } options ? await ReadAsync(paths, options, p, hints) : null;
            });
            if (r != null && !_closed && ReferenceEquals(paths, _paths)) ShowResult(r);   // sonst inzwischen neue Auswahl
        }

        /// <summary>
        /// Liest die Auswahl mit den schon abgefragten Grenzwerten ein (im Hintergrund) und speichert die Befundliste. KI-Hinweise des vorigen
        /// Ergebnisses (<paramref name="hints"/>), die noch gelten, kommen dazu (<see cref="CleanupHints.Keep"/>; nicht in die Befundliste).
        /// </summary>
        static async Task<CheckResult?> ReadAsync(IReadOnlyList<string> paths, Func<string, Options> options, Progress p, IReadOnlyList<Rec>? hints = null)
            => await Task.Run(() =>
            {
                ReadStarting?.Invoke();
                CheckResult r = CheckRun.Run(paths, options, p, cache: true);
                if (hints is { Count: > 0 }) CleanupHints.Keep(r, hints, paths);
                return r;
            });

        /// <summary>Nur für Tests: läuft im Hintergrund unmittelbar vor jedem Einlesen (z. B. um dort Esc zu drücken).</summary>
        internal static Action? ReadStarting;

        /// <summary>
        /// Die KI-Hinweise des angezeigten Ergebnisses (auf dem UI-Thread gelesen), wenn es zur Auswahl <paramref name="paths"/> gehört: ein neues
        /// Einlesen, eine weitere Prüfung oder neue Grenzwerte ersetzen sie nicht – das tut erst ein neuer Hinweislauf.
        /// </summary>
        List<Rec> HintsToKeep(IReadOnlyList<string> paths)
            => _result != null && ReferenceEquals(paths, _paths) ? _result.Recs.Where(x => x.Cat == C.KiHint).ToList() : [];

        /// <summary>Zeitgrenze, bis zu der die Auswahl sagen muss, was Ordner ist (Tests verkürzen sie).</summary>
        internal static TimeSpan DirProbeLimit = TimeSpan.FromSeconds(10);

        /// <summary>
        /// <see cref="OptionsMap"/> für die Auswahl: welche Pfade Ordner sind, fragt das Dateisystem im Hintergrund (ein Netzlaufwerk kann hängen –
        /// nie auf dem UI-Thread, Anti-Freeze), mit Zeitgrenze; danach liest der UI-Thread die Grenzwerte aus den Bedienelementen. Null: die
        /// Auswahl antwortet nicht (Hinweis in der Statuszeile), dann wird nicht geprüft. Abbrechen (<see cref="Progress.Cancel"/> von
        /// <paramref name="progress"/>: Esc, „Abbrechen“, neue Auswahl) beendet das Warten sofort, ebenfalls mit null („Abgebrochen.“).
        /// </summary>
        async Task<Func<string, Options>?> OptionsMapAsync(IReadOnlyList<string> paths, Progress progress)
        {
            Task<HashSet<string>> probe = Task.Run(() => paths.Where(p => DirExists(p)).ToHashSet(StringComparer.OrdinalIgnoreCase));
            var waited = System.Diagnostics.Stopwatch.StartNew();
            // in kurzen Schritten warten, damit Abbrechen nicht bis zur Zeitgrenze hängt
            while (!probe.IsCompleted && !progress.Cancel && waited.Elapsed < DirProbeLimit)
                await Task.WhenAny(probe, Task.Delay(50));
            if (!probe.IsCompleted) _ = probe.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);   // läuft weiter, das Ergebnis wird verworfen
            if (_closed) return null;
            if (progress.Cancel)
            {
                // eine neue Auswahl hat abgebrochen, nicht der Benutzer: kein rotes „Abgebrochen.“ – die neue Auswahl wird gleich eingelesen
                if (ReferenceEquals(paths, _paths)) ShowStatus(L.T("Abgebrochen."), error: true);
                return null;
            }
            if (!probe.IsCompleted)
            {
                ShowStatus(L.T("Die Auswahl antwortet nicht – nichts geprüft. Später erneut versuchen (F5)."), error: true);
                return null;
            }
            return OptionsMap(paths, await probe);
        }

        /// <summary>Grenzwerte je möglichem Prüfordner der Auswahl, auf dem UI-Thread gelesen – für die Arbeit im Hintergrund. <paramref name="dirs"/>: die Pfade der Auswahl, die Ordner sind.</summary>
        Func<string, Options> OptionsMap(IReadOnlyList<string> paths, HashSet<string> dirs)
        {
            var map = new Dictionary<string, Options>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                string dir = dirs.Contains(path) ? path : Path.GetDirectoryName(path) ?? path;
                Options o = OptionsFor(dir.Length > 3 ? dir.TrimEnd('\\') : dir);
                map[dir] = o;
                map[o.Root] = o;
                if (Path.GetDirectoryName(dir) is { } parent && !map.ContainsKey(parent)) map[parent] = OptionsFor(parent);
            }
            Options fallback = map.Values.FirstOrDefault() ?? OptionsFor(@"C:\");
            return dir => map.TryGetValue(dir, out Options? o) ? o : CopyFor(fallback, dir);
        }

        /// <summary>Gleiche Grenzwerte für einen anderen Ordner (ohne Zugriff auf die Bedienelemente).</summary>
        static Options CopyFor(Options o, string root) => new()
        {
            Root = root, MaxPath = o.MaxPath, MaxName = o.MaxName, MaxItems = o.MaxItems, PrefixLen = o.PrefixLen, MaxDepth = o.MaxDepth,
            MaxSize = o.MaxSize, Deep = o.Deep, ICloud = o.ICloud, ByteNames = o.ByteNames, Exclude = o.Exclude,
        };

        /// <summary>
        /// Beim Öffnen: liegt für alle gewählten Ordner eine gespeicherte Befundliste vor, gleich diese zeigen (mit Stand); sonst einlesen – mit
        /// denselben Grenzwerten, die Auswahl wird nur einmal abgefragt. Beschäftigt ab dem Start, ohne Lücke zwischen Abfrage und Einlesen.
        /// </summary>
        async Task OpenAsync()
        {
            if (_paths.Count == 0) return;
            if (!Idle) { _reopen = true; return; }   // läuft noch etwas (z. B. die Abfrage der vorigen Auswahl): danach von selbst
            IReadOnlyList<string> paths = _paths;
            CheckResult? r = await HoldAsync("Lese ein …", async p =>
            {
                _started = paths;
                if (await OptionsMapAsync(paths, p) is not { } options || _closed || !ReferenceEquals(paths, _paths)) return null;
                return await Task.Run(() => CheckRun.FromCache(paths, options)) ?? await ReadAsync(paths, options, p);
            });
            if (r != null && !_closed && ReferenceEquals(paths, _paths)) ShowResult(r);
        }

        void ScheduleReevaluate()
        {
            if (_loading || _result is not { Sources.Count: > 0 }) return;
            _reeval.Stop();
            _reeval.Start();
        }

        /// <summary>Grenzwerte oder Ziele geändert: Befunde ohne erneutes Einlesen neu bewerten (nur Pfad-, Namen-, Größen-, Ebenen- und Mengengrenzen).</summary>
        async Task ReevaluateAsync()
        {
            if (_closed || _result is not { } r || !Idle || r.Sources.Count == 0) return;
            var map = new Dictionary<string, Options>(StringComparer.OrdinalIgnoreCase);
            foreach (CheckSource src in r.Sources) map[src.Root] = OptionsFor(src.Root);
            IReadOnlyList<string> paths = _paths;
            List<Rec> hints = HintsToKeep(paths);
            CheckResult? n = await Task.Run(() =>
            {
                CheckResult? res = CheckRun.Reevaluate(r, root => map[root]);
                if (res != null && hints.Count > 0) CleanupHints.Keep(res, hints, paths);
                return res;
            });
            if (_closed || n == null || !ReferenceEquals(r, _result) || !Idle) return;
            _lastAction = L.T("Mit den geänderten Grenzwerten neu bewertet, ohne neu einzulesen.");
            _lastActionError = false;
            ShowResult(n);
        }

        void ShowResult(CheckResult r)
        {
            _result = r;
            string head = r.Heading ?? L.F("Geprüft: {0} Dateien, {1} Ordner, {2} · {3} Befunde", r.Files.ToString(@"N0", CultureInfo.CurrentCulture),
                r.Dirs.ToString(@"N0", CultureInfo.CurrentCulture), Fmt.Size(r.Bytes), r.Recs.Count.ToString(@"N0", CultureInfo.CurrentCulture));
            if (r.CachedAt is { } at)
                head = L.F("Stand vom {0} (gespeicherte Befundliste) – Änderungen danach fehlen; F5 prüft neu.", at.ToString(@"g", CultureInfo.CurrentCulture)) + "\n" + head;
            if (r.Cancelled) head = L.T("Abgebrochen – die Befunde sind unvollständig.") + " " + head;
            if (r.Problems.Count > 0) head += "\n" + string.Join("\n", r.Problems);
            bool error = r.Cancelled || r.Problems.Count > 0;
            if (_lastAction != null) { head = _lastAction + "\n" + head; error |= _lastActionError; _lastAction = null; }
            ShowStatus(head, error);
            ShowCategories();
        }

        void ShowCategories()
        {
            string? keep = _catBox.SelectedIndex > 0 ? _cats.ElementAtOrDefault(_catBox.SelectedIndex - 1) : null;
            _cats = _result == null ? [] : _result.Recs.Select(r => r.Cat).Distinct().OrderBy(c => L.T(c), StringComparer.CurrentCulture).ToList();
            // beim Neuaufbau der Auswahlliste nicht zwischendurch „Alle Kategorien“ zeigen (das verlöre die Bildlaufposition)
            _fillingCats = true;
            try
            {
                _catBox.Items.Clear();
                _catBox.Items.Add(L.F("Alle Kategorien ({0})", _result?.Recs.Count ?? 0));
                foreach (string c in _cats) _catBox.Items.Add(L.F("{0} ({1})", L.T(c), _result!.Recs.Count(r => r.Cat == c)));
                int at = keep == null ? 0 : _cats.IndexOf(keep) + 1;
                _catBox.SelectedIndex = Math.Max(0, at);
            }
            finally { _fillingCats = false; }
            ShowList();
        }

        List<string> _cats = [];
        bool _fillingCats;
        // was die Liste zuletzt zeigte: Kategorie und Auswahl im Dateimanager – gleich geblieben, bleibt die Bildlaufposition
        string? _listCat;
        IReadOnlyList<string>? _listPaths;

        void ShowList()
        {
            if (_result == null)
            {
                _shown = [];
                _list.ItemsSource = Array.Empty<Rec>();
                _listPaths = null;
                ShowDetail();
                return;
            }
            string? cat = _catBox.SelectedIndex > 0 ? _cats.ElementAtOrDefault(_catBox.SelectedIndex - 1) : null;
            // dieselbe Kategorie derselben Auswahl neu aufgebaut (nach einer Aktion, Neubewertung, F5): an der Stelle bleiben
            bool same = ReferenceEquals(_listPaths, _paths) && _listCat == cat && _shown.Count > 0;
            (int Index, string Path)? top = same ? TopRow() : null;
            _listCat = cat;
            _listPaths = _paths;
            _shown = cat == null ? _result.Recs : _result.Recs.Where(r => r.Cat == cat).ToList();
            // die Befunde selbst; ihre Zeilen legt die Vorlage nur für den sichtbaren Teil an (FindingRow)
            _list.ItemsSource = _shown;
            // nichts vorgewählt: ohne Auswahl wirken die Knöpfe auf alle angezeigten Befunde (die Beschriftung nennt die Zahl)
            _list.SelectedIndex = -1;
            if (_shown.Count > 0)
            {
                // andere Kategorie oder Auswahl: oben beginnen (die Liste behielte sonst die Bildlaufposition der vorigen);
                // sonst die bisher oberste sichtbare Zeile wieder zeigen – derselbe Befund, wenn es ihn noch gibt
                int at = 0;
                if (top is { } t)
                {
                    at = -1;
                    for (int i = 0; i < _shown.Count && at < 0; i++)
                        if (string.Equals(_shown[i].FullPath, t.Path, StringComparison.OrdinalIgnoreCase)) at = i;
                    if (at < 0) at = Math.Min(t.Index, _shown.Count - 1);
                }
                _list.ScrollIntoView(at);
            }
            ShowDetail();
        }

        /// <summary>Die oberste sichtbare Zeile der Liste (Index und Pfad ihres Befunds); null = keine.</summary>
        (int Index, string Path)? TopRow()
        {
            double y = _list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.Offset.Y ?? 0;
            int best = -1;
            foreach (Control c in _list.GetRealizedContainers())
            {
                int i = _list.IndexFromContainer(c);
                if (i < 0 || i >= _shown.Count || !c.IsVisible || c.Bounds.Bottom <= y) continue;
                if (best < 0 || i < best) best = i;
            }
            return best < 0 ? null : (best, _shown[best].FullPath);
        }

        /// <summary>Die gewählten Befunde in der Reihenfolge der Liste.</summary>
        IReadOnlyList<Rec> Picked
        {
            get
            {
                IReadOnlyList<int> sel = _list.Selection.SelectedIndexes;
                if (sel.Count == 0) return [];
                var idx = new List<int>(sel.Count);
                foreach (int i in sel) if (i >= 0 && i < _shown.Count) idx.Add(i);
                idx.Sort();
                var res = new List<Rec>(idx.Count);
                for (int k = 0; k < idx.Count; k++) if (k == 0 || idx[k] != idx[k - 1]) res.Add(_shown[idx[k]]);
                return res;
            }
        }

        /// <summary>
        /// Worauf eine Aktion wirkt (eine Regel für Knöpfe, Tasten und Menü): die gewählten Befunde; ist nichts gewählt, alle angezeigten.
        /// <c>Picked</c>: ob es die gewählten sind.
        /// </summary>
        (IReadOnlyList<Rec> Recs, bool Picked) Scope
        {
            get
            {
                IReadOnlyList<Rec> p = Picked;
                return p.Count > 0 ? (p, true) : (_shown, false);
            }
        }

        /// <summary>„3 markierte Befunde“ bzw. „alle 12 angezeigten Befunde“ – für Hinweise und Rückfragen.</summary>
        static string ScopeText(int n, bool picked)
            => picked ? (n == 1 ? L.T("1 markierter Befund") : L.F("{0} markierte Befunde", n)) : L.F("alle {0} angezeigten Befunde", n);

        /// <summary>Die Cursorzeile: die zuletzt angeklickte bzw. mit der Tastatur erreichte, wenn sie gewählt ist, sonst die erste gewählte.</summary>
        Rec? Current => CurrentOf(Picked);

        Rec? CurrentOf(IReadOnlyList<Rec> picked)
        {
            int a = _list.Selection.AnchorIndex;
            if (a >= 0 && a < _shown.Count && _list.Selection.IsSelected(a)) return _shown[a];
            return picked.Count > 0 ? picked[0] : null;
        }

        void ShowDetail()
        {
            IReadOnlyList<Rec> picked = Picked;
            Rec? cur = CurrentOf(picked);
            UpdateButtons(picked, cur);
            ShowAllBox(picked.Count);
            _detail.Text = cur is { } r
                ? (picked.Count > 1 ? L.F("{0} markierte Elemente", picked.Count) + "\n" : "")
                  + L.T(r.Cat) + " · " + L.T(r.Problem) + (r.Detail.Length > 0 ? " – " + r.Detail : "") + "\n" + r.FullPath
                  + (r.IsDir ? "" : "\n" + Fmt.Size(r.Size))
                : "";
        }

        /// <summary>Kopfkästchen nach der Markierung: keiner, alle angezeigten oder teilweise (unbestimmt).</summary>
        void ShowAllBox(int picked)
        {
            _all.IsEnabled = _shown.Count > 0;
            _all.IsChecked = picked == 0 ? false : picked >= _shown.Count ? true : null;
            // Name und Hinweis sagen, was ein Klick (oder die Leertaste) jetzt tut: sind alle markiert, hebt er die Markierung auf
            bool all = _shown.Count > 0 && picked >= _shown.Count;
            AutomationProperties.SetName(_all, all ? L.T("Markierung aller Befunde aufheben") : L.T("Alle Befunde markieren"));
            ToolTip.SetTip(_all, all ? L.T("Markierung aller angezeigten Befunde aufheben") : L.T("Alle angezeigten Befunde markieren bzw. keinen"));
        }

        /// <summary>Kopfkästchen geklickt (oder Leertaste darauf): sind alle angezeigten markiert, keinen; sonst alle.</summary>
        void ToggleAll()
        {
            int n = _shown.Count;
            if (n > 0 && Picked.Count < n) _list.Selection.SelectRange(0, n - 1);
            else _list.Selection.Clear();
            ShowAllBox(Picked.Count);   // auch wenn sich nichts geändert hat: das Kästchen selbst hat schon umgeschaltet
        }

        /// <summary>Kästchen einer Zeile: nur diese Zeile markieren bzw. die Markierung aufheben, die übrigen bleiben.</summary>
        void Toggle(ListBoxItem item, bool on)
        {
            int i = _list.IndexFromContainer(item);
            if (i >= 0) Mark(i, on);
        }

        void Mark(int i, bool on)
        {
            if (i < 0 || i >= _shown.Count) return;
            if (on)
            {
                _list.Selection.Select(i);
                _list.Selection.AnchorIndex = i;   // Umschalt+Klick danach: Bereich ab hier, wie im Explorer
            }
            else _list.Selection.Deselect(i);
        }

        /// <summary>Leertaste: die Zeile mit dem Tastaturfokus umschalten (ohne Zeile mit Fokus: die Cursorzeile).</summary>
        void ToggleFocused(Visual? source)
        {
            ListBoxItem? item = source as ListBoxItem ?? source?.FindAncestorOfType<ListBoxItem>();
            int i = item != null ? _list.IndexFromContainer(item) : _list.Selection.AnchorIndex;
            if (i < 0 || i >= _shown.Count) return;
            Mark(i, !_list.Selection.IsSelected(i));
        }

        /// <summary>Was ein Bildschirmleser für eine Zeile sagt: Kategorie, Problem, Pfad, Detail.</summary>
        static string RowName(Rec r) => string.Join(", ", new[] { L.T(r.Cat), L.T(r.Problem), r.FullPath, r.Detail }.Where(c => c.Length > 0));

        /// <summary>
        /// Eine Zeile der Befundliste (Vorlage der virtualisierten Liste, wird für andere Befunde wiederverwendet): Kästchen, Kategorie,
        /// Problem, Pfad, Detail. Das Kästchen zeigt, ob die Zeile markiert ist (IsSelected ihres ListBoxItem) – es ist keine eigene
        /// Markierung. Es nimmt keinen Fokus (die Liste behält ihn; Leertaste kreuzt an); ein Klick darauf meldet nur diese Zeile.
        /// </summary>
        sealed class FindingRow : Grid
        {
            readonly CheckBox _check = new() { Focusable = false, IsTabStop = false, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            readonly TextBlock[] _cells = new TextBlock[4];
            readonly Action<ListBoxItem, bool> _toggle;
            ListBoxItem? _item;
            bool _sync;

            public FindingRow(Action<ListBoxItem, bool> toggle)
            {
                _toggle = toggle;
                ColumnDefinitions = new ColumnDefinitions(Widths);
                Children.Add(_check);
                for (int i = 0; i < _cells.Length; i++)
                {
                    _cells[i] = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                    SetColumn(_cells[i], i + 1);
                    Children.Add(_cells[i]);
                }
                _check.IsCheckedChanged += (_, _) =>
                {
                    if (_sync || _item == null) return;
                    _toggle(_item, _check.IsChecked == true);
                    Sync();   // falls die Liste die Zeile nicht (mehr) kennt: das Kästchen zeigt wieder die echte Markierung
                };
                DataContextChanged += (_, _) => Show();
            }

            protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
            {
                base.OnAttachedToVisualTree(e);
                _item = this.FindAncestorOfType<ListBoxItem>();
                if (_item != null) _item.PropertyChanged += OnItemChanged;
                Sync();
            }

            protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
            {
                if (_item != null) _item.PropertyChanged -= OnItemChanged;
                _item = null;
                base.OnDetachedFromVisualTree(e);
            }

            void OnItemChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
            {
                if (e.Property == ListBoxItem.IsSelectedProperty) Sync();
            }

            void Sync()
            {
                _sync = true;
                _check.IsChecked = _item?.IsSelected == true;
                _sync = false;
            }

            void Show()
            {
                Rec? r = DataContext as Rec;
                string[] cells = r == null ? ["", "", "", ""] : [L.T(r.Cat), L.T(r.Problem), r.FullPath, r.Detail];
                for (int i = 0; i < cells.Length; i++) _cells[i].Text = cells[i];
                AutomationProperties.SetName(this, r == null ? null : RowName(r));
                AutomationProperties.SetName(_check, r == null ? null : L.F("Befund markieren: {0}", r.FullPath));   // der volle Pfad: viele Befunde heißen gleich (desktop.ini)
            }
        }

        void UpdateButtons() => UpdateButtons(Picked, null);

        /// <summary>Knöpfe nach Zustand und Auswahl: Beschriftung mit der Zahl der betroffenen Befunde, Hinweis worauf sie wirken bzw. warum nicht.</summary>
        void UpdateButtons(IReadOnlyList<Rec> picked, Rec? cur)
        {
            bool idle = Idle;
            _runButton.IsEnabled = idle && _paths.Count > 0;
            _cancelButton.IsEnabled = _progress != null;
            _showButton.IsEnabled = (cur ?? CurrentOf(picked)) != null;
            _exportButton.IsEnabled = idle && _shown.Count > 0;
            bool isPicked = picked.Count > 0;
            IReadOnlyList<Rec> scope = isPicked ? picked : _shown;
            string on = L.F("Wirkt auf {0}.", ScopeText(scope.Count, isPicked));
            int deletable = Deletable(picked).Count;   // KI-Hinweise nie endgültig
            _deleteButton.Content = L.F("_Endgültig löschen ({0}) …", deletable);
            _deleteButton.IsEnabled = idle && deletable > 0;
            string? deleteTip = DeleteBlocked(picked, deletable) ?? L.F("Wirkt auf {0}.", ScopeText(deletable, true));
            if (deletable > 0 && deletable < picked.Count) deleteTip += " " + HintsNeverPermanent;
            ToolTip.SetTip(_deleteButton, deleteTip);
            int[] counts = CheckActions.Counts(scope, marked: isPicked);
            bool ready = idle && _result != null;
            // angezeigte KI-Hinweise ohne Markierung: Bereinigen lässt sie aus und sagt es (die markierten gehören zu den angezeigten)
            int hintsLeftOut = _shown.Count(x => x.Cat == C.KiHint) - (isPicked ? picked.Count(x => x.Cat == C.KiHint) : 0);
            void Fix(Button b, CheckFix fix, string label)
            {
                int n = counts[(int)fix];
                b.Content = L.F(label, n);
                b.IsEnabled = ready && n > 0;
                string? tip = !ready ? null : n > 0 ? on : NothingFor(fix);
                if (tip != null && fix == CheckFix.Clean && hintsLeftOut > 0) tip += " " + HintsOnlyMarked;
                ToolTip.SetTip(b, tip);
            }
            Fix(_cleanButton, CheckFix.Clean, "_Bereinigen ({0}) …");
            Fix(_repairButton, CheckFix.Repair, "Namen _reparieren ({0}) …");
            Fix(_namesButton, CheckFix.ShortNames, "_Namen kürzen ({0}) …");
            Fix(_pathsButton, CheckFix.ShortPaths, "P_fade kürzen ({0}) …");
            _moreButton.IsEnabled = idle && _paths.Count > 0;
            UpdateKi();
        }

        /// <summary>Grund, wenn eine KI-Funktion nicht eingerichtet ist (wie bei den KI-Befehlen).</summary>
        static string NotConfigured => new KiBlockedException(KiGateResult.NotConfigured).Message;

        /// <summary>
        /// „KI beim Kürzen“ und „KI-Aufräum-Hinweise …“ nach der Verfügbarkeit ihrer Funktion (Zwischenspeicher, ohne Dateizugriff); nicht
        /// eingerichtet: gesperrt, der Grund als Hinweis.
        /// </summary>
        void UpdateKi()
        {
            bool shorten = _host.KiAvailable(KiFeature.ShortenNames);
            _kiBox.IsEnabled = shorten;
            ToolTip.SetTip(_kiBox, shorten
                ? L.T("Namen, die sich mit den Abkürzungen nicht sinnvoll kürzen lassen, schlägt die KI vor. Gesendet werden nur Namen und der Name des Ordners – keine Inhalte, keine vollständigen Pfade.")
                : NotConfigured);
            bool hints = _host.KiAvailable(KiFeature.CleanupHints);
            _hintsItem.IsEnabled = hints;
            ToolTip.SetTip(_hintsItem, hints
                ? L.T("Die KI schaut sich Namen, Größe, Datum und Endung von bis zu 400 Dateien der Auswahl an (keine Inhalte, keine vollständigen Pfade) und nennt Kopien, ältere Fassungen, Installer, temporäre und alte große Dateien. Die Hinweise erscheinen als Befunde „KI-Hinweis“; „Bereinigen“ nimmt sie nur, wenn sie markiert sind.")
                : NotConfigured);
        }

        /// <summary>
        /// Die obersten der Pfade (ohne Doppelte; was in einem anderen liegt, geht mit diesem) – sortiert, in einem Durchgang (O(n log n)).
        /// Der Trenner sortiert vor allen anderen Zeichen, damit der Inhalt eines Ordners direkt auf ihn folgt („a“, „a\x“, „a b“).
        /// </summary>
        internal static List<string> TopMost(IEnumerable<string> paths)
        {
            static string Key(string p) => p.TrimEnd('\\').Replace('\\', '\u0001');
            var sorted = paths.Select(p => (Path: p, Key: Key(p))).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToList();
            var res = new List<string>(sorted.Count);
            string? last = null;
            foreach (var (path, key) in sorted)
            {
                if (last != null && (string.Equals(key, last, StringComparison.OrdinalIgnoreCase)
                    || key.StartsWith(last + "\u0001", StringComparison.OrdinalIgnoreCase))) continue;
                res.Add(path);
                last = key;
            }
            return res;
        }

        void ShowStatus(string text, bool error)
        {
            _status.Text = text;
            _status.Classes.Set("error", error);
        }

        Task ShowInFilesAsync(Rec? r) => r != null ? _host.ShowInFilesAsync(r.Dir, r.Name) : Task.CompletedTask;

        /// <summary>Pfad kopieren: die vollen Pfade der Befunde, je Zeile einer (wie „Als Pfad kopieren“ im Hauptfenster).</summary>
        async Task CopyPathsAsync(IReadOnlyList<Rec> recs)
        {
            List<string> paths = recs.Select(r => r.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (paths.Count == 0 || Clipboard is not { } clipboard) return;
            await clipboard.SetTextAsync(string.Join(Environment.NewLine, paths));
            ShowStatus(paths.Count == 1 ? L.T("Pfad kopiert") : L.F("{0} Pfade kopiert", paths.Count), error: false);
        }

        /// <summary>
        /// Endgültig löschen der gewählten Befunde wie im Hauptfenster: zählen im Hintergrund, Rückfrage (<see cref="DeleteDialog"/>, Standard
        /// Abbrechen, „lässt sich nicht rückgängig machen“), dann <see cref="DeleteJob"/> in der Warteschlange; danach Zusammenfassung mit
        /// den Fehlern je Eintrag und neu prüfen. Was in einem gewählten Ordner liegt, geht mit diesem.
        /// </summary>
        async Task DeletePermanentAsync(IReadOnlyList<Rec> recs)
        {
            if (_closed || !Idle) return;
            // nie implizit alle angezeigten: endgültig gelöscht wird nur, was markiert ist (wie im Hauptfenster)
            if (recs.Count == 0) { ShowStatus(NothingMarked, error: true); return; }
            // KI-Hinweise nie endgültig: ein Pfad geht nur, wenn er auch als anderer Befund markiert ist
            recs = Deletable(recs);
            if (recs.Count == 0) { ShowStatus(HintsNeverPermanent, error: true); return; }
            string? what = recs.Count == 1 ? null : ScopeText(recs.Count, picked: true);
            string[] full = recs.Select(r => r.FullPath).ToArray();
            IFileSystem fs = _host.Fs;
            (List<string> paths, DeleteSummary summary) = await Task.Run(() =>
            {
                List<string> top = TopMost(full);
                return (top, DeleteJob.Measure(fs, top, CancellationToken.None));
            });
            if (_closed) return;
            if (!Idle) { ShowStatus(BusyReason, error: true); return; }
            if (await OverlayWindow.ShowAsync(this, new DeleteDialog(summary, permanent: true, noRecycle: false, what)) is not true) return;
            if (_closed) return;
            if (!Idle) { ShowStatus(BusyReason, error: true); return; }
            Job? job = _host.DeletePermanent(paths);
            if (_closed) return;   // die Warteschlange arbeitet ihn ab; dieses Fenster ist zu
            if (job == null) { ShowStatus(L.T("Endgültig löschen ist gerade nicht möglich."), error: true); return; }
            _job = job;
            ShowStatus(L.T("Lösche … (abbrechen lässt es sich in den Aufträgen des Hauptfensters)"), error: false);
            UpdateButtons();
            try
            {
                await job.Completion;
            }
            finally
            {
                _job = null;
                if (!_closed) UpdateButtons();
            }
            if (_closed) return;
            IReadOnlyList<JobIssue> issues = job.Issues;
            int gone = job.PathChanges.Count;
            var lines = new List<string> { L.F("{0}: {1} von {2} gelöscht, {3} Fehler", L.T("Endgültig löschen"), gone, paths.Count, issues.Count) };
            if (job.State == JobState.Cancelled) lines.Add(L.T("Abgebrochen."));
            lines.AddRange(issues.Take(5).Select(i => i.Path + ": " + i.Message));
            if (issues.Count > 5) lines.Add(L.F("… und {0} weitere", issues.Count - 5));
            _lastAction = string.Join("\n", lines);
            _lastActionError = issues.Count > 0 || gone < paths.Count;
            await CheckAsync();
        }

        /// <summary>Arbeit im Hintergrund mit Fortschritt in der Statuszeile und „Abbrechen“; null = abgebrochen oder schon beschäftigt.</summary>
        Task<T?> BusyAsync<T>(string text, Func<Progress, T> work) where T : class => HoldAsync<T>(text, async p =>
        {
            T result = await Task.Run(() => work(p));
            return p.Cancel ? null : result;
        });

        /// <summary>Grenzwerte je Prüfordner, wie sie jetzt im Fenster stehen (auf dem UI-Thread gelesen).</summary>
        Func<string, Options> OptionsSnapshot(CheckResult r)
        {
            var map = new Dictionary<string, Options>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, List<Rec>> part in r.Parts) map[part.Key] = OptionsFor(part.Key);
            return root => map[root];
        }

        /// <summary>
        /// „Bereinigen“: Datenmüll, leere Ordner, überzählige gleiche Kopien und markierte KI-Hinweise nach Rückfrage in die Quarantäne (ein
        /// Unterordner je Lauf, darunter der Ursprungspfad). KI-Hinweise gehen nur mit, wenn <paramref name="picked"/> (die markierten Befunde);
        /// angezeigte ohne Markierung nennt die Rückfrage.
        /// </summary>
        async Task CleanAsync(IReadOnlyList<Rec> scope, bool picked)
        {
            if (_closed || _result is not { } r || !Idle) return;
            CleanPlan plan = CheckActions.PlanClean(r, scope, picked, _shown);
            List<Rec> junk = plan.Junk, empty = plan.Empty, dups = plan.Dups, hints = plan.Hints, kept = plan.HintsKept;
            string? leftOut = plan.HintsLeftOut > 0 ? HintsOnlyMarked : null;
            if (plan.Count == 0)
            {
                // nur Hinweise ohne Markierung: allein der Satz dazu; sonst bleibt von gleichen Dateien je Gruppe eine
                string nothing = L.T("Nichts zu bereinigen – von inhaltlich gleichen Dateien bleibt je Gruppe immer eine.");
                ShowStatus(leftOut != null && kept.Count == 0 ? leftOut : leftOut == null ? nothing : nothing + " " + leftOut, error: false);
                return;
            }
            string q = ResilienzPaths.Quarantine;
            var what = new List<string>();
            if (junk.Count > 0) what.Add(L.F("{0} Elemente Datenmüll", junk.Count.ToString(@"N0", CultureInfo.CurrentCulture)));
            if (dups.Count > 0) what.Add(L.F("{0} inhaltlich gleiche Dateien (je Gruppe bleibt eine; ohne Auswahl die mit dem kürzesten Pfad)", dups.Count.ToString(@"N0", CultureInfo.CurrentCulture)));
            if (empty.Count > 0) what.Add(L.F("{0} leere Ordner (wird ein Ordner darüber dadurch leer, auch dieser)", empty.Count.ToString(@"N0", CultureInfo.CurrentCulture)));
            if (hints.Count > 0) what.Add(hints.Count == 1 ? L.T("1 markierter KI-Hinweis") : L.F("{0} markierte KI-Hinweise", hints.Count.ToString(@"N0", CultureInfo.CurrentCulture)));
            string msg = L.F("Betrifft {0}.", ScopeText(scope.Count, picked)) + "\n" + L.F("In den Quarantäne-Ordner verschoben werden: {0}", string.Join(L.T(" und "), what))
                + (leftOut == null ? "" : "\n" + leftOut)
                + (kept.Count == 0 ? "" : "\n" + L.F("{0} markierte KI-Hinweise bleiben: Von inhaltlich gleichen Dateien bleibt je Gruppe eine.", kept.Count.ToString(@"N0", CultureInfo.CurrentCulture)))
                + "\n" + q + "\n\n" + L.T("Von dort lassen sie sich über Rückgängig wiederherstellen.");
            if (!await ConfirmDialog.AskAsync(this, msg, L.T("_Verschieben"), L.T("Abbrechen"), yesIsDefault: false) || _closed) return;
            string run = Path.Combine(q, DateTime.Now.ToString(@"yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture));
            // leere Ordner je Prüfordner: ein dadurch leer gewordener Ordner darüber geht mit, höchstens bis unter den Prüfordner
            var roots = r.Parts.Select(x => x.Key).ToList();
            List<Rec>? res = await BusyAsync("Verschiebe in Quarantäne …", p =>
            {
                List<Rec> done = Engine.ExecDelete(junk.Concat(dups).Concat(hints).ToList(), run, false, p);
                done.AddRange(kept.Select(x => Engine.SkippedQuarantine(x, CleanPlan.KeptReason)));
                foreach (var group in empty.GroupBy(x => roots.Where(k => x.FullPath.StartsWith(k.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(k => k.Length).FirstOrDefault() ?? x.Dir))
                {
                    if (p.Cancel) break;
                    done.AddRange(Engine.ExecEmptyDirs(group.ToList(), group.Key, run, false, p));
                }
                return done;
            });
            await FinishAsync(L.T("Bereinigen (Quarantäne)"), res);
        }

        /// <summary>Namen reparieren bzw. kürzen: Vorschläge planen (beim Kürzen auf Wunsch mit KI), zeigen, die gewählten umbenennen.</summary>
        async Task RenameAsync(CheckFix fix, IReadOnlyList<Rec> scope, bool picked)
        {
            if (_result is not { } r || !Idle) return;
            string title = fix switch
            {
                CheckFix.Repair => L.T("Namen reparieren"),
                CheckFix.ShortNames => L.T("Namen kürzen"),
                _ => L.T("Pfade kürzen"),
            };
            List<KeyValuePair<string, string>> abbr = fix == CheckFix.Repair ? new() : Abbr.ForShortening(await _host.TermsAsync());
            KiService? ki = _host.Ki;
            // nur mit eingerichteter Funktion (ein früher gesetztes Häkchen bleibt gespeichert, gilt dann aber nicht)
            AiNames? ai = fix != CheckFix.Repair && _kiBox.IsChecked == true && ki != null && _host.KiAvailable(KiFeature.ShortenNames) ? new AiNames() : null;
            Func<string, Options> options = OptionsSnapshot(r);
            List<RenameProposal>? props = await BusyAsync("Erzeuge Vorschläge …", p => CheckActions.Plan(r, fix, scope, options, abbr, p, ai));
            if (props == null) { ShowStatus(L.T("Abgebrochen – es wurde nichts geändert."), error: false); return; }
            string? note = null;
            if (ai != null && ki != null && ai.Pending.Count > 0)
            {
                var p = new Progress();
                _progress = p;
                UpdateButtons();
                _timer.Start();
                string? problem;
                try
                {
                    problem = await NameKi.ShortenAsync(ki, ai, L.Current, abbr, p, interactive: true, confirmedNow: false, jobId: null!, default);
                }
                finally
                {
                    _timer.Stop();
                    _progress = null;
                    UpdateButtons();
                }
                if (p.Cancel) { ShowStatus(L.T("Abgebrochen – es wurde nichts geändert."), error: false); return; }
                ai.Collecting = false;
                note = problem != null ? problem + " " + L.T("Es werden die Vorschläge der Regeln verwendet.") : L.F("{0} Namen wurden der KI zum Kürzen vorgelegt.", ai.Pending.Count);
                props = await BusyAsync("Erzeuge Vorschläge …", q => CheckActions.Plan(r, fix, scope, options, abbr, q, ai));
                if (props == null) { ShowStatus(L.T("Abgebrochen – es wurde nichts geändert."), error: false); return; }
            }
            if (props.Count == 0) { ShowStatus(L.F("{0}: keine Vorschläge – es wurde nichts geändert.", title), error: false); return; }
            if (_closed) return;
            string scopeNote = L.F("Betrifft {0}.", ScopeText(scope.Count, picked));
            var dialog = new ProposalsWindow(title, props, note == null ? scopeNote : scopeNote + "\n" + note);
            if (!await dialog.ShowDialog<bool>(this)) { ShowStatus(L.T("Abgebrochen – es wurde nichts geändert."), error: false); return; }
            List<RenameProposal> chosen = props.Where(x => x.Checked && !string.Equals(x.OldName, x.NewName, StringComparison.Ordinal)).ToList();
            if (chosen.Count == 0) return;
            List<Rec>? res = await BusyAsync("Benenne um …", p => Engine.ExecRenames(chosen, p));
            await FinishAsync(title, res);
        }

        /// <summary>
        /// Nach einer Änderung: gelungene Schritte als eine Aktion ins Rückgängig-Journal, an die Listen-Tabs melden, Zusammenfassung, neu
        /// prüfen. <paramref name="res"/> null = abgebrochen, bevor etwas geschah.
        /// </summary>
        async Task FinishAsync(string title, List<Rec>? res)
        {
            if (res == null) { ShowStatus(L.T("Abgebrochen."), error: true); return; }
            var steps = CheckActions.Steps(res);
            string? journalProblem = null;
            if (steps.Count > 0)
            {
                UndoJournal? journal = _host.Undo;
                IFileSystem fs = _host.Fs;
                await Task.Run(() =>
                {
                    var undo = new UndoRecorder(journal, title, UndoRecorder.UserOrigin);
                    foreach (var (renamed, from, to) in steps) undo.AddAt(fs, renamed ? UndoStepKind.Renamed : UndoStepKind.Moved, from, to);
                    undo.Commit(m => journalProblem = m);
                });
                _host.Changed(steps.Select(x => new PathChange(x.From, x.Renamed ? x.To : null)).ToList());
            }
            int errors = res.Count(x => x.Cat == C.ResErr), skipped = res.Count(x => x.Cat == C.ResSkip);
            var lines = new List<string> { L.F("{0}: {1} erledigt, {2} übersprungen, {3} Fehler", title, steps.Count, skipped, errors) };
            lines.AddRange(res.Where(x => x.Cat != C.ResOk).Take(5).Select(x => x.FullPath + ": " + x.Status));
            if (journalProblem != null) lines.Add(journalProblem);
            _lastAction = string.Join("\n", lines);
            _lastActionError = errors > 0 || journalProblem != null;
            await CheckAsync();
        }

        MenuItem MoreItem(string header, Func<Task> action, string tip)
        {
            var item = new MenuItem { Header = header };
            ToolTip.SetTip(item, tip);
            item.Click += (_, _) => Run(action);
            return item;
        }

        /// <summary>Weitere Prüfung im Hintergrund; ihr Ergebnis ersetzt die Liste (F5 zeigt wieder das Audit).</summary>
        Task OtherAsync(string text, Func<IReadOnlyList<string>, Func<string, Options>, Progress, CheckResult> work)
            => OtherAsync(text, null, (paths, options, _, p) => work(paths, options, p));

        /// <summary>
        /// Wie oben, vorher wird auf Wunsch eine Datei gewählt (<paramref name="pick"/>; null = abgebrochen, nichts geschieht). Das Fenster ist ab
        /// dem Start beschäftigt – auch während der Dateiauswahl und der Abfrage der Auswahl –, eine zweite Aktion startet in dieser Zeit nicht.
        /// </summary>
        async Task OtherAsync(string text, Func<Task<string?>>? pick, Func<IReadOnlyList<string>, Func<string, Options>, string?, Progress, CheckResult> work)
        {
            IReadOnlyList<string> paths = _paths;
            if (paths.Count == 0) return;
            List<Rec> hints = HintsToKeep(paths);
            bool started = false;   // false: schon beschäftigt, keine Datei gewählt oder die Auswahl antwortet nicht (Hinweis steht schon da)
            CheckResult? r = await HoldAsync(pick == null ? text : null, async p =>
            {
                string? file = null;
                if (pick != null)
                {
                    if ((file = await pick()) == null || _closed) return null;
                    p.Text = L.T(text);
                    ShowStatus(p.Text, error: false);
                }
                if (await OptionsMapAsync(paths, p) is not { } options) return null;   // abgebrochen oder keine Antwort: Hinweis steht da
                started = true;
                CheckResult res = await Task.Run(() =>
                {
                    CheckResult x = work(paths, options, file, p);
                    if (hints.Count > 0) CleanupHints.Keep(x, hints, paths);
                    return x;
                });
                return p.Cancel ? null : res;
            });
            if (_closed || !started) return;
            if (r == null) { ShowStatus(L.T("Abgebrochen."), error: true); return; }
            if (ReferenceEquals(paths, _paths)) ShowResult(r);
        }

        Task ContentAsync() => OtherAsync("Prüfe Dateiinhalte …", CheckProof.Content);

        Task ManifestAsync() => OtherAsync("Berechne Prüfsummen …", PickManifestSave ?? PickManifestSaveAsync,
            (paths, options, file, p) => CheckProof.Manifest(paths, options, file!, p));

        Task VerifyAsync() => OtherAsync("Prüfe gegen Prüfsummenliste …", PickManifestOpen ?? PickManifestOpenAsync,
            (paths, options, file, p) => CheckProof.Verify(paths, options, file!, p));

        static FilePickerFileType Sha256Type => new(L.T("Prüfsummenliste (SHA-256)")) { Patterns = [@"*.sha256", @"*.txt"] };

        async Task<IStorageFolder?> ProofFolderAsync()
        {
            try
            {
                string dir = Path.Combine(ResilienzPaths.Check, @"Nachweise");
                // anlegen und auflösen im Hintergrund (Dateisystem nie auf dem UI-Thread), mit Zeitgrenze; ohne Ordner schlägt der Dialog keinen vor
                IStorageProvider storage = StorageProvider;
                return await Task.Run(async () =>
                {
                    Directory.CreateDirectory(dir);
                    return await storage.TryGetFolderFromPathAsync(dir).ConfigureAwait(false);
                }).WaitAsync(DirProbeLimit);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException) { return null; }
        }

        async Task<string?> PickManifestSaveAsync()
        {
            string name = _paths.Count == 1 ? Path.GetFileName(_paths[0].TrimEnd('\\')) : L.T("Auswahl");
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = L.T("Prüfsummenliste speichern"), SuggestedStartLocation = await ProofFolderAsync(),
                SuggestedFileName = L.T("Pruefsummen") + "-" + name + "-" + DateTime.Now.ToString(@"yyMMdd-HHmm", CultureInfo.InvariantCulture) + @".sha256",
                DefaultExtension = @"sha256", FileTypeChoices = [Sha256Type], ShowOverwritePrompt = true,
            });
            return LocalPath(file);
        }

        async Task<string?> PickManifestOpenAsync()
        {
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("Prüfsummenliste wählen"), SuggestedStartLocation = await ProofFolderAsync(), AllowMultiple = false,
                FileTypeFilter = [Sha256Type, FilePickerFileTypes.All],
            });
            return LocalPath(files.Count > 0 ? files[0] : null);
        }

        string? LocalPath(IStorageFile? file)
        {
            if (file == null) return null;
            using (file)
            {
                string? path = file.TryGetLocalPath();
                if (path == null) ShowStatus(L.T("Nur Dateien mit einem lokalen Pfad lassen sich verwenden."), error: true);
                return path;
            }
        }

        async Task ExportAsync()
        {
            if (_shown.Count == 0) return;
            string? path = PickExport != null ? await PickExport() : await PickExportAsync();
            if (path == null) return;
            var recs = _shown.ToList();
            try
            {
                await Task.Run(() => Csv.Write(L.T("Prüfen"), recs, null, path));
                ShowStatus(L.F("Exportiert: {0}", path), error: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowStatus(L.F("Die Datei ließ sich nicht schreiben: {0}", e.Message), error: true);
            }
        }

        async Task<string?> PickExportAsync()
        {
            var csv = new FilePickerFileType(L.T("CSV für Excel")) { Patterns = ["*.csv"], MimeTypes = ["text/csv"] };
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = L.T("Befunde exportieren"), SuggestedFileName = L.T("Befunde") + @".csv", DefaultExtension = @"csv", FileTypeChoices = [csv], ShowOverwritePrompt = true,
            });
            if (file == null) return null;
            using (file)
            {
                string? path = file.TryGetLocalPath();
                if (path == null) ShowStatus(L.T("Nur Dateien mit einem lokalen Pfad lassen sich verwenden."), error: true);
                return path;
            }
        }
    }
}
