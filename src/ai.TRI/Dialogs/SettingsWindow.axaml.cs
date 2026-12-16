using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Controls;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aitri.Dialogs
{
    /// <summary>Was eine Änderung im Einstellungsfenster außer dem Speichern auslöst.</summary>
    public enum SettingsEffect
    {
        /// <summary>Nur speichern (Rückfrage Papierkorb, Kopier-Vorgaben – sie gelten beim nächsten Mal).</summary>
        Other,
        /// <summary>Hell, dunkel oder wie das System.</summary>
        Theme,
        /// <summary>Schriftart, Schriftgröße, Zeilenhöhe der Listen.</summary>
        List,
        /// <summary>Sprache: alle offenen Texte neu setzen.</summary>
        Language,
        /// <summary>Versteckte Dateien in allen Tabs.</summary>
        Hidden,
        /// <summary>„Infobereich beim Anmelden starten“: Autostart-Eintrag nach der Regel prüfen (<see cref="AutostartPolicy"/>).</summary>
        Autostart,
    }

    /// <summary>
    /// Einstellungsfenster (Strg+,) als Überlagerung oben in der Fenstermitte: Suchfeld (filtert die Optionen nach Name; der Name der Gruppe
    /// und die Unterüberschrift zählen mit), darunter die Gruppen Anpassen (Knöpfe zu Tastenbelegung, Spalten, Favoriten), Aussehen (Thema,
    /// Schriftart, Schriftgröße, Markierung, kompakte Zeilen), Sprache, Dateien (versteckte anzeigen, Rückfrage Papierkorb, Vorgaben beim Kopieren), Programme (externe Betrachter und Editoren je Dateityp: Endungen,
    /// Programm – eintippen oder über die Dateiauswahl „…“ –, Argumente; hinzufügen, entfernen), KI (SettingsWindow.Ki.cs: Anbieter,
    /// Funktionen, Monatslimit, Verbrauch), Jobs („Infobereich beim Anmelden starten“, „Absenderliste verwalten …“; beim Einschalten Hinweise, z. B. wenn die exe auf einem
    /// Netzlaufwerk liegt) und Speicherort (Ordner, portabel oder APPDATA,
    /// Hinweis, wenn nicht gespeichert werden kann). Jede Änderung steht sofort in den <see cref="AppSettings"/> und wird dem Aufrufer gemeldet,
    /// der sie anwendet und speichert – ein „Abbrechen“ gibt es deshalb nicht: Enter (Standardknopf „Schließen“) und Esc schließen. Enter oder
    /// ↓ im Suchfeld springen zur ersten passenden Option; Zugriffstasten mit Alt.
    /// </summary>
    public partial class SettingsWindow : Overlay
    {
        /// <summary>
        /// Eine Option: ihre Zeile (wird gefiltert), woraus ihr Name kommt, was den Fokus bekommt, Gruppe und ggf. Unterüberschrift; mit
        /// <paramref name="Shown"/> nur dann sichtbar, wenn sie gerade etwas zu bieten hat (Funktionen mit KI erst mit einem Anbieter).
        /// </summary>
        sealed record Option(string Id, Control Row, Control Label, Control? Input, StackPanel Group, TextBlock? SubHeader = null, Func<bool>? Shown = null);

        /// <summary>Eine Regel der Gruppe „Programme“ als Zeile: Endungen, Programm, Dateiauswahl, Argumente, Entfernen.</summary>
        internal sealed record ToolRuleRow(Grid Row, TextBox Extensions, TextBox Program, Button Browse, TextBox Arguments, Button Remove);

        readonly List<Option> _options = new();
        readonly Dictionary<string, StackPanel> _groups;
        readonly List<ToolRuleRow> _viewerRows = new(), _editorRows = new();
        AppSettings _s = new();
        List<string> _fonts = new();
        Action<SettingsEffect> _changed = _ => { };
        Func<Task<string?>>? _pickProgram;
        Func<Task<IReadOnlyList<string>>>? _autostartHints;
        Func<string, Task> _runCommand = _ => Task.CompletedTask;
        IKeyMapHost? _keys;   // ohne: keine Auswahl der Tastenvorlage
        TerminalInfo? _terminals;   // ohne: keine Gruppe „Terminal“
        List<TerminalShell> _terminalShells = new();   // die Einträge der Auswahl „Shell“
        bool _portable;
        string? _initialGroup;   // F19: an dieser Gruppe öffnen
        bool _updating;      // Felder werden vom Programm gefüllt: deren Änderung nicht als Eingabe werten

        public SettingsWindow()
        {
            InitializeComponent();
            ThemeLabel.Target = ThemeBox;
            FontLabel.Target = FontBox;
            SizeLabel.Target = SizeBox;
            MarkLabel.Target = MarkBox;
            LanguageLabel.Target = LanguageBox;
            KeysTemplateLabel.Target = KeysTemplateBox;
            TerminalShellLabel.Target = TerminalShellBox;
            TerminalProfileLabel.Target = TerminalProfileBox;
            TerminalArgsLabel.Target = TerminalArgsBox;
            _groups = new Dictionary<string, StackPanel>(StringComparer.Ordinal)
            {
                ["operation"] = OperationGroup, ["appearance"] = AppearanceGroup, ["language"] = LanguageGroup, ["files"] = FilesGroup, [@"terminal"] = TerminalGroup, ["programs"] = ProgramsGroup,
                [@"naming"] = NamingGroup, [@"jobs"] = JobsGroup, ["place"] = PlaceGroup, [McpCommands.SettingsGroup] = McpGroup,
            };
            _options.AddRange(new Option[]
            {
                new(@"keyTemplate", KeysTemplateRow, KeysTemplateLabel, KeysTemplateBox, OperationGroup, Shown: () => _keys != null),
                new("keyMap", KeyMapButton, KeyMapButton, KeyMapButton, OperationGroup),
                new("columns", ColumnsButton, ColumnsButton, ColumnsButton, OperationGroup),
                new("favorites", FavoritesButton, FavoritesButton, FavoritesButton, OperationGroup),
                new("theme", ThemeRow, ThemeLabel, ThemeBox, AppearanceGroup),
                new("font", FontRow, FontLabel, FontBox, AppearanceGroup),
                new("fontSize", SizeRow, SizeLabel, SizeBox, AppearanceGroup),
                new("mark", MarkRow, MarkLabel, MarkBox, AppearanceGroup),
                new("compact", CompactBox, CompactBox, CompactBox, AppearanceGroup),
                new("language", LanguageRow, LanguageLabel, LanguageBox, LanguageGroup),
                new("hidden", HiddenBox, HiddenBox, HiddenBox, FilesGroup),
                new("confirmRecycle", RecycleBox, RecycleBox, RecycleBox, FilesGroup),
                new("copyVerify", VerifyBox, VerifyBox, VerifyBox, FilesGroup, CopyHeader),
                new("copyKeepTimes", KeepTimesBox, KeepTimesBox, KeepTimesBox, FilesGroup, CopyHeader),
                new("copyKeepAttributes", KeepAttributesBox, KeepAttributesBox, KeepAttributesBox, FilesGroup, CopyHeader),
                new("copyOnlyNewer", OnlyNewerBox, OnlyNewerBox, OnlyNewerBox, FilesGroup, CopyHeader),
                new(@"terminalShell", TerminalShellRow, TerminalShellLabel, TerminalShellBox, TerminalGroup, TerminalInfo, Shown: () => _terminals != null),
                new(@"terminalWt", TerminalWtBox, TerminalWtBox, TerminalWtBox, TerminalGroup, TerminalInfo, Shown: () => _terminals is { WindowsTerminal: true }),
                new(@"terminalProfile", TerminalProfileRow, TerminalProfileLabel, TerminalProfileBox, TerminalGroup, TerminalInfo,
                    Shown: () => _terminals is { WindowsTerminal: true }),
                new(@"terminalArgs", TerminalArgsRow, TerminalArgsLabel, TerminalArgsBox, TerminalGroup, TerminalInfo, Shown: () => _terminals != null),
                new("viewers", ViewersSection, ViewersHeader, AddViewerButton, ProgramsGroup),
                new("editors", EditorsSection, EditorsHeader, AddEditorButton, ProgramsGroup),
                // der Knopf öffnet die eigene Überlagerung (McpSettingsWindow); gefunden auch über die Zeile darunter (z. B. „Claude“, „Freigabe“)
                new(@"mcp", McpRow, McpButton, McpButton, McpGroup, McpInfo),
                new(@"trayAtLogon", TrayAtLogonBox, TrayAtLogonBox, TrayAtLogonBox, JobsGroup),
                new("place", PlaceRow, PlaceLabel, null, PlaceGroup),
                new(@"log", LogRow, LogLabel, null, PlaceGroup, LogInfo),
            });
            AddViewerButton.Click += (_, _) => AddRule(viewers: true);
            AddEditorButton.Click += (_, _) => AddRule(viewers: false);

            SearchBox.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
            SearchBox.TextChanged += (_, _) => Filter();
            CloseButton.Click += (_, _) => Cancel();
            KeyMapButton.Click += (_, _) => RunHub("app.keymap");
            ColumnsButton.Click += (_, _) => RunHub("view.columns");
            FavoritesButton.Click += (_, _) => RunHub("nav.favorites");
            McpButton.Click += (_, _) => RunHub(McpCommands.SettingsId);
            NamingButton.Click += (_, _) => RunHub("naming.settings");

            ThemeBox.SelectionChanged += (_, _) =>
            {
                if (ThemeBox.SelectedIndex is >= 0 and <= 2) Apply(SettingsEffect.Theme, () => _s.Theme = (ThemeMode)ThemeBox.SelectedIndex);
            };
            FontBox.SelectionChanged += (_, _) =>
            {
                int i = FontBox.SelectedIndex;
                if (i >= 0) Apply(SettingsEffect.List, () => _s.FontFamily = i == 0 ? "" : _fonts[i - 1]);
            };
            SizeBox.ValueChanged += (_, _) =>
            {
                if (SizeBox.Value is decimal v) Apply(SettingsEffect.List, () => _s.FontSize = (double)v);
            };
            MarkBox.SelectionChanged += (_, _) =>
            {
                if (MarkBox.SelectedIndex is >= 0 and <= 1) Apply(SettingsEffect.List, () => _s.Mark = (MarkStyle)MarkBox.SelectedIndex);
            };
            CompactBox.IsCheckedChanged += (_, _) => Apply(SettingsEffect.List, () => _s.Compact = CompactBox.IsChecked == true);
            LanguageBox.SelectionChanged += (_, _) => OnLanguageChosen();
            KeysTemplateBox.SelectionChanged += (_, _) => OnKeysTemplateChosen();
            HiddenBox.IsCheckedChanged += (_, _) => Apply(SettingsEffect.Hidden, () => _s.ShowHidden = HiddenBox.IsChecked == true);
            RecycleBox.IsCheckedChanged += (_, _) => Apply(SettingsEffect.Other, () => _s.ConfirmRecycle = RecycleBox.IsChecked == true);
            VerifyBox.IsCheckedChanged += (_, _) => Apply(SettingsEffect.Other, () => _s.Copy.Verify = VerifyBox.IsChecked == true);
            KeepTimesBox.IsCheckedChanged += (_, _) => Apply(SettingsEffect.Other, () => _s.Copy.KeepTimes = KeepTimesBox.IsChecked == true);
            KeepAttributesBox.IsCheckedChanged += (_, _) => Apply(SettingsEffect.Other, () => _s.Copy.KeepAttributes = KeepAttributesBox.IsChecked == true);
            OnlyNewerBox.IsCheckedChanged += (_, _) => Apply(SettingsEffect.Other, () => _s.Copy.OnlyNewer = OnlyNewerBox.IsChecked == true);
            TrayAtLogonBox.IsCheckedChanged += (_, _) => OnTrayAtLogonChanged();
            TerminalShellBox.SelectionChanged += (_, _) =>
            {
                int i = TerminalShellBox.SelectedIndex;
                if (i >= 0 && i < _terminalShells.Count) Apply(SettingsEffect.Other, () => Terminal.Shell = _terminalShells[i]);
            };
            TerminalWtBox.IsCheckedChanged += (_, _) => Apply(SettingsEffect.Other, () => Terminal.UseWindowsTerminal = TerminalWtBox.IsChecked == true);
            TerminalProfileBox.TextChanged += (_, _) => Apply(SettingsEffect.Other, () => Terminal.WtProfile = TerminalProfileBox.Text ?? "");
            TerminalArgsBox.TextChanged += (_, _) => Apply(SettingsEffect.Other, () => Terminal.ExtraArgs = TerminalArgsBox.Text ?? "");
        }

        TerminalSettings Terminal => _s.Terminal ??= new TerminalSettings();

        /// <param name="settings">Die geltenden Einstellungen; das Fenster ändert sie direkt.</param>
        /// <param name="place">Wo gespeichert wird (nur zur Anzeige).</param>
        /// <param name="fonts">Installierte Schriftarten (<see cref="InstalledFonts"/>).</param>
        /// <param name="changed">Nach jeder Änderung (UI-Thread): anwenden und speichern.</param>
        /// <param name="pickProgram">Dateiauswahl für ein Programm (Knopf „…“); liefert den Pfad oder null. Ohne: nur eintippen.</param>
        /// <param name="ki">Die KI-Einstellungen (Gruppe „KI“); ohne: keine solche Gruppe.</param>
        /// <param name="search">Gruppe „Suche“ zeigen (Knopf zu <see cref="SearchSettingsWindow"/>); ohne: keine solche Gruppe.</param>
        /// <param name="group">Öffnen an dieser Gruppe (Fokus auf ihrer ersten Option); null: im Suchfeld.</param>
        /// <param name="autostartHints">
        /// Hinweise beim Einschalten von „Infobereich beim Anmelden starten“ (ermittelt im Hintergrund: exe auf Netzlaufwerk oder
        /// Wechseldatenträger, kein Job mit Zeitplan); ohne: keine Hinweise.
        /// </param>
        public SettingsWindow(AppSettings settings, SettingsPlace place, IReadOnlyList<string> fonts, Action<SettingsEffect> changed,
            Func<Task<string?>>? pickProgram = null, IKiSettingsHost? ki = null, Func<Task<IReadOnlyList<string>>>? autostartHints = null,
            Func<string, Task>? runCommand = null, bool search = false, string? group = null, IKeyMapHost? keys = null,
            TerminalInfo? terminals = null) : this()
        {
            _keys = keys;
            _terminals = terminals;
            _initialGroup = group;
            if (runCommand != null) _runCommand = runCommand;
            _s = settings;
            _changed = changed;
            _pickProgram = pickProgram;
            _autostartHints = autostartHints;
            _fonts = fonts.ToList();
            if (settings.FontFamily.Length > 0 && !_fonts.Contains(settings.FontFamily, StringComparer.OrdinalIgnoreCase))
                _fonts.Insert(0, settings.FontFamily);   // von Hand eingetragen oder nicht (mehr) installiert: bleibt wählbar
            _portable = place.Portable;

            _updating = true;
            try
            {
                SizeBox.Value = (decimal)Math.Clamp(double.IsFinite(settings.FontSize) ? settings.FontSize : 13, 6, 40);
                CompactBox.IsChecked = settings.Compact;
                HiddenBox.IsChecked = settings.ShowHidden;
                RecycleBox.IsChecked = settings.ConfirmRecycle;
                VerifyBox.IsChecked = settings.Copy.Verify;
                KeepTimesBox.IsChecked = settings.Copy.KeepTimes;
                KeepAttributesBox.IsChecked = settings.Copy.KeepAttributes;
                OnlyNewerBox.IsChecked = settings.Copy.OnlyNewer;
                TrayAtLogonBox.IsChecked = settings.TrayAtLogon;
                TerminalWtBox.IsChecked = Terminal.UseWindowsTerminal;
                TerminalProfileBox.Text = Terminal.WtProfile;
                TerminalArgsBox.Text = Terminal.ExtraArgs;
                PlacePath.Text = place.Dir;
                PlaceWarning.IsVisible = !place.CanSave;
            }
            finally { _updating = false; }
            if (ki != null) InitKi(ki);
            if (search) InitSearch();
            ShowChoices();
        }

        /// <summary>Die Vorlagen in der eingestellten Sprache, die geltende gewählt (ohne Wirtsfenster: leer).</summary>
        void ShowKeysTemplate()
        {
            if (_keys == null) return;
            bool was = _updating;
            _updating = true;
            try
            {
                KeysTemplateBox.ItemsSource = KeyMapTemplates.Names.Select(KeyMapWindow.TemplateName).ToList();
                KeysTemplateBox.SelectedIndex = Array.IndexOf(KeyMapTemplates.Names, _keys.Keys.Template);
            }
            finally { _updating = was; }
        }

        /// <summary>Vorlage gewählt: laden (eigene Änderungen nur nach Rückfrage verwerfen); F-Tasten-Leiste und Menüs folgen sofort.</summary>
        void OnKeysTemplateChosen()
        {
            int i = KeysTemplateBox.SelectedIndex;
            if (_updating || _keys == null || i < 0 || i >= KeyMapTemplates.Names.Length) return;
            _ = LoadKeysTemplateAsync(_keys, KeyMapTemplates.Names[i]);
        }

        async Task LoadKeysTemplateAsync(IKeyMapHost keys, string template)
        {
            try
            {
                await KeyMapWindow.LoadTemplateAsync(keys, template);
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: die bisherige Belegung gilt weiter, die Auswahl zeigt sie wieder
                Trace.TraceError(@"SettingsWindow: Vorlage " + template + ": " + ex);
            }
            if (IsClosed) return;
            ShowKeysTemplate();
            KeysTemplateBox.Focus(NavigationMethod.Tab);
        }

        /// <summary>Knopf der Gruppe „Anpassen“: der Befehl öffnet seine Überlagerung und ersetzt damit diese Einstellungen.</summary>
        void RunHub(string commandId) => _ = _runCommand(commandId);

        // für Tests
        internal IReadOnlyList<string> VisibleOptions => _options.Where(o => o.Row.IsVisible).Select(o => o.Id).ToList();
        internal bool GroupVisible(string id) => _groups[id].IsVisible;
        internal string GroupHeader(string id) => GroupHeaderOf(_groups[id]).Text ?? "";
        internal bool NoMatchVisible => NoMatch.IsVisible;
        internal IReadOnlyList<string> ThemeItems => (IReadOnlyList<string>)ThemeBox.ItemsSource!;
        internal string PlaceText => PlacePath.Text + " · " + PlaceKind.Text;
        internal bool PlaceWarningVisible => PlaceWarning.IsVisible;
        internal IReadOnlyList<ToolRuleRow> ViewerRows => _viewerRows;
        internal IReadOnlyList<ToolRuleRow> EditorRows => _editorRows;

        /// <summary>
        /// Fokus ins Suchfeld; mit einer Gruppe (F19, z. B. „Suchorte verwalten“) auf deren erste Option, die Gruppe wird sichtbar gerollt.
        /// </summary>
        public override void FocusInitial()
        {
            if (_initialGroup != null && _groups.TryGetValue(_initialGroup, out StackPanel? g) && g.IsVisible
                && _options.FirstOrDefault(o => o.Group == g && o.Row.IsVisible && o.Input is { IsEffectivelyEnabled: true }) is { Input: { } input })
            {
                g.BringIntoView();
                FocusSoon(input);
                return;
            }
            SearchBox.Focus(NavigationMethod.Tab);
        }

        /// <summary>Namen der installierten Schriftarten, sortiert (leer, wenn die Plattform keine nennt).</summary>
        public static IReadOnlyList<string> InstalledFonts()
        {
            try
            {
                return FontManager.Current.SystemFonts
                    .Select(f => f.Name)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, StringComparer.Create(FileColumns.Culture, ignoreCase: true))
                    .ToList();
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: ohne Liste bleibt die Standardschrift wählbar
                Trace.TraceWarning("Schriftarten: " + ex.GetType().Name + ": " + ex.Message);
                return Array.Empty<string>();
            }
        }

        void Apply(SettingsEffect effect, Action set)
        {
            if (_updating) return;
            set();
            _changed(effect);
        }

        /// <summary>
        /// Andere Sprache: der Aufrufer setzt alle offenen Texte neu (auch die <c>{l:Tr}</c>-Texte hier); die Auswahllisten dieses Fensters
        /// baut es danach selbst neu – nicht mitten in der Auswahl, die das ausgelöst hat.
        /// </summary>
        void OnLanguageChosen()
        {
            int i = LanguageBox.SelectedIndex;
            if (_updating || i < 0 || i > L.Codes.Length) return;
            string code = i == 0 ? "" : L.Codes[i - 1];
            if (code == _s.Language) return;
            Apply(SettingsEffect.Language, () => _s.Language = code);
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsClosed) ShowChoices();
            });
        }

        /// <summary>
        /// „Infobereich beim Anmelden starten“: speichern und den Autostart-Eintrag prüfen lassen (<see cref="SettingsEffect.Autostart"/>);
        /// beim Einschalten die Hinweise (Netzlaufwerk, Wechseldatenträger, kein Job mit Zeitplan) unter dem Schalter, beim Ausschalten weg.
        /// </summary>
        void OnTrayAtLogonChanged()
        {
            if (_updating) return;
            bool on = TrayAtLogonBox.IsChecked == true;
            Apply(SettingsEffect.Autostart, () => _s.TrayAtLogon = on);
            TrayAtLogonHint.IsVisible = false;
            TrayAtLogonHint.Text = "";
            if (on && _autostartHints != null) _ = ShowAutostartHintsAsync(_autostartHints);
        }

        async Task ShowAutostartHintsAsync(Func<Task<IReadOnlyList<string>>> hints)
        {
            IReadOnlyList<string> found;
            try
            {
                found = await hints();
            }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: ohne Hinweis bleibt der Schalter, wie er ist
                Trace.TraceWarning(@"SettingsWindow: autostart hints " + ex.GetType().Name);
                return;
            }
            if (IsClosed || TrayAtLogonBox.IsChecked != true || found.Count == 0) return;
            TrayAtLogonHint.Text = string.Join(" ", found);
            TrayAtLogonHint.IsVisible = true;
        }

        /// <summary>Auswahllisten und Art des Speicherorts in der eingestellten Sprache, mit der geltenden Wahl.</summary>
        void ShowChoices()
        {
            _updating = true;
            try
            {
                ThemeBox.ItemsSource = new[] { L.T("Wie das System"), L.T("Hell"), L.T("Dunkel") };
                ThemeBox.SelectedIndex = Math.Clamp((int)_s.Theme, 0, 2);
                MarkBox.ItemsSource = new[] { L.T("Akzentfarbe mit Häkchen"), L.T("Rot mit Häkchen") };
                MarkBox.SelectedIndex = Math.Clamp((int)_s.Mark, 0, 1);
                FontBox.ItemsSource = new[] { L.T("(Standard)") }.Concat(_fonts).ToList();
                int font = _s.FontFamily.Length == 0 ? -1 : _fonts.FindIndex(f => string.Equals(f, _s.FontFamily, StringComparison.OrdinalIgnoreCase));
                FontBox.SelectedIndex = font + 1;
                LanguageBox.ItemsSource = new[] { L.T("Wie das System") }.Concat(L.Names).ToList();
                LanguageBox.SelectedIndex = Array.IndexOf(L.Codes, _s.Language) + 1;   // unbekannt: wie das System
                ShowKeysTemplate();
                ShowTerminalShells();
                PlaceKind.Text = _portable ? L.T("portabel (neben dem Programm)") : L.T("APPDATA (im Benutzerprofil)");
                ShowLog();
                ShowRules(viewers: true);
                ShowRules(viewers: false);
                ShowKi();
            }
            finally { _updating = false; }
            Filter();
        }

        /// <summary>
        /// Auswahl „Shell“: Automatisch, dann die erkannten Shells; eine gewählte, die es nicht (mehr) gibt, bleibt mit Hinweis wählbar.
        /// </summary>
        void ShowTerminalShells()
        {
            if (_terminals == null) return;
            var shells = new List<TerminalShell> { TerminalShell.Auto };
            var names = new List<string> { L.T(_terminals.WindowsTerminal ? "Automatisch (Standardprofil des Windows Terminals)" : "Automatisch (Windows PowerShell)") };
            foreach (TerminalChoice t in _terminals.Shells)
            {
                shells.Add(t.Shell);
                names.Add(TerminalName(t.Shell, t.Version));
            }
            if (!shells.Contains(Terminal.Shell))
            {
                shells.Add(Terminal.Shell);
                names.Add(L.F("{0} – nicht gefunden", TerminalName(Terminal.Shell, null)));
            }
            _terminalShells = shells;
            TerminalShellBox.ItemsSource = names;
            TerminalShellBox.SelectedIndex = shells.IndexOf(Terminal.Shell);
        }

        static string TerminalName(TerminalShell shell, string? version) => shell switch
        {
            TerminalShell.WindowsPowerShell => @"Windows PowerShell 5.1",
            TerminalShell.PowerShell => version != null ? @"PowerShell " + version : @"PowerShell 7",
            TerminalShell.Cmd => L.T("Eingabeaufforderung (cmd)"),
            TerminalShell.GitBash => @"Git Bash",
            _ => L.T("Automatisch"),
        };

        /// <summary>Programmprotokoll: Pfad der Datei und was darin steht; ohne Protokoll der Grund.</summary>
        void ShowLog()
        {
            LogPath.Text = AppLog.FilePath ?? "";
            LogPath.IsVisible = AppLog.FilePath != null;
            LogInfo.Text = AppLog.FilePath != null
                ? L.T("Start und Ende, Warnungen, Fehler und Abbrüche, Suchindex, KI-Aufrufe und Job-Läufe – ohne Dateiinhalte und Schlüssel. Höchstens fünf Dateien zu je 1 MB. Öffnen: Befehlspalette, „Programmprotokoll öffnen“.")
                : L.T("Es wird kein Programmprotokoll geschrieben: Der Einstellungsordner ist nicht beschreibbar.");
        }

        // ---- Programme ----

        List<ToolRule> RulesOf(bool viewers) => viewers ? _s.Tools.Viewers : _s.Tools.Editors;

        List<ToolRuleRow> RowsOf(bool viewers) => viewers ? _viewerRows : _editorRows;

        /// <summary>Baut die Zeilen der Betrachter bzw. Editoren neu (beim Öffnen, nach Sprachwechsel und Entfernen).</summary>
        void ShowRules(bool viewers)
        {
            (viewers ? ViewersList : EditorsList).Children.Clear();
            RowsOf(viewers).Clear();
            foreach (ToolRule rule in RulesOf(viewers)) AddRow(viewers, rule);
        }

        /// <summary>„… hinzufügen“: neue leere Regel (Argumente %1), der Cursor steht in ihren Endungen.</summary>
        void AddRule(bool viewers)
        {
            var rule = new ToolRule();
            Apply(SettingsEffect.Other, () => RulesOf(viewers).Add(rule));
            FocusSoon(AddRow(viewers, rule).Extensions);
        }

        /// <summary>Entfernen: die Regel ist weg und gespeichert; der Fokus geht auf die nachrückende Zeile, sonst auf „… hinzufügen“.</summary>
        void RemoveRule(bool viewers, ToolRule rule)
        {
            List<ToolRule> rules = RulesOf(viewers);
            int at = rules.IndexOf(rule);
            if (at < 0) return;
            Apply(SettingsEffect.Other, () => rules.RemoveAt(at));
            ShowRules(viewers);
            List<ToolRuleRow> rows = RowsOf(viewers);
            FocusSoon(rows.Count > 0 ? rows[Math.Min(at, rows.Count - 1)].Extensions : viewers ? AddViewerButton : AddEditorButton);
        }

        ToolRuleRow AddRow(bool viewers, ToolRule rule)
        {
            var extensions = new TextBox { Text = rule.Extensions, PlaceholderText = L.T("Endungen") };
            var program = new TextBox { Text = rule.Program, PlaceholderText = L.T("Programm") };
            var browse = new Button { Content = "…", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
            var arguments = new TextBox { Text = rule.Arguments, PlaceholderText = "%1" };
            var remove = new Button { Content = L.T("Entfernen"), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
            AutomationProperties.SetName(extensions, L.T("Endungen"));
            AutomationProperties.SetName(program, L.T("Programm"));
            AutomationProperties.SetName(browse, L.T("Programm wählen …"));
            AutomationProperties.SetName(arguments, L.T("Argumente"));
            AutomationProperties.SetName(remove, L.T("Regel entfernen"));
            ToolTip.SetTip(extensions, L.T("Endungen durch ; getrennt, z. B. jpg;png"));
            ToolTip.SetTip(browse, L.T("Programm wählen …"));
            ToolTip.SetTip(arguments, L.T("Argumente; %1 steht für die Datei"));
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*,Auto,110,Auto"), ColumnSpacing = 4 };
            Control[] cells = [extensions, program, browse, arguments, remove];
            for (int i = 0; i < cells.Length; i++)
            {
                Grid.SetColumn(cells[i], i);
                grid.Children.Add(cells[i]);
            }
            extensions.TextChanged += (_, _) => Apply(SettingsEffect.Other, () => rule.Extensions = extensions.Text ?? "");
            program.TextChanged += (_, _) => Apply(SettingsEffect.Other, () => rule.Program = program.Text ?? "");
            arguments.TextChanged += (_, _) => Apply(SettingsEffect.Other, () => rule.Arguments = arguments.Text ?? "");
            browse.Click += (_, _) => _ = BrowseAsync(program);
            remove.Click += (_, _) => RemoveRule(viewers, rule);
            var row = new ToolRuleRow(grid, extensions, program, browse, arguments, remove);
            RowsOf(viewers).Add(row);
            (viewers ? ViewersList : EditorsList).Children.Add(grid);
            return row;
        }

        /// <summary>„…“: Programm über die Dateiauswahl; der Pfad landet im Feld (und damit in der Regel).</summary>
        async Task BrowseAsync(TextBox program)
        {
            if (_pickProgram == null) return;
            try
            {
                if (await _pickProgram() is { } path) program.Text = path;
            }
            catch (Exception ex)
            {
                // die Auswahl des Systems scheiterte: das Feld bleibt, wie es ist (der Pfad lässt sich eintippen)
                Trace.TraceError("Programm wählen: " + ex);
            }
            if (!IsClosed) program.Focus(NavigationMethod.Tab);
        }

        /// <summary>Fokus auf ein gerade (neu) angelegtes Element – sofort, sonst sobald es angeordnet ist.</summary>
        void FocusSoon(Control target)
        {
            if (target.Focus(NavigationMethod.Tab)) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsClosed) target.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }

        /// <summary>Zeigt nur die Optionen, in deren Namen (samt Gruppe und Unterüberschrift) jedes Suchwort vorkommt.</summary>
        void Filter()
        {
            string[] words = (SearchBox.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            CompareInfo compare = FileColumns.Culture.CompareInfo;
            foreach (Option o in _options)
            {
                string text = TextOf(GroupHeaderOf(o.Group)) + " " + TextOf(o.SubHeader) + " " + TextOf(o.Label);
                o.Row.IsVisible = (o.Shown?.Invoke() ?? true) && words.All(w => compare.IndexOf(text, w, System.Globalization.CompareOptions.IgnoreCase) >= 0);
            }
            foreach (StackPanel g in _groups.Values) g.IsVisible = _options.Any(o => o.Group == g && o.Row.IsVisible);
            CopyHeader.IsVisible = _options.Any(o => o.SubHeader == CopyHeader && o.Row.IsVisible);
            NoMatch.IsVisible = !_options.Any(o => o.Row.IsVisible);
        }

        static TextBlock GroupHeaderOf(StackPanel group) => group.Children.OfType<TextBlock>().First();

        /// <summary>Sichtbarer Text eines Beschriftungselements, ohne die Markierung der Zugriffstaste.</summary>
        static string TextOf(Control? c) => (c switch
        {
            ContentControl cc => cc.Content as string,
            TextBlock tb => tb.Text,
            _ => null,
        } ?? "").Replace("_", "", StringComparison.Ordinal);

        /// <summary>Enter oder ↓ im Suchfeld: zur ersten sichtbaren Option (Enter schließt hier nicht).</summary>
        void OnSearchKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Enter or Key.Down)) return;
            _options.FirstOrDefault(o => o.Row.IsVisible && o.Input != null)?.Input!.Focus(NavigationMethod.Tab);
            e.Handled = true;
        }
    }
}
