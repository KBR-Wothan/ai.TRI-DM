using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aitri
{
    /// <summary>Was das Fenster „KI-Programme (MCP)“ vom Programm braucht. Alles mit Dateien läuft im Hintergrund.</summary>
    public interface IMcpSettingsHost
    {
        /// <summary>mcp.json lesen (Hintergrund; eine kaputte Datei wird gesichert wie alle Einstellungen, dann gelten die Vorgaben).</summary>
        Task<McpSettings> LoadAsync();

        /// <summary>mcp.json atomar speichern (Hintergrund, der Reihe nach); <paramref name="snapshot"/> gehört danach dem Host. Fehler meldet er.</summary>
        Task SaveAsync(McpSettings snapshot);

        /// <summary>Darf gespeichert werden (sonst nur ansehen)?</summary>
        bool CanSave { get; }

        /// <summary>Die laufende ai.TRI.exe (Eintrag für die KI-Programme).</summary>
        string ExePath { get; }

        /// <summary>Vergleich von Pfaden wie das Dateisystem.</summary>
        StringComparer Names { get; }

        /// <summary>Die Konfiguration von Claude Desktop (<see cref="ClaudeDesktopConfig.Target"/>, Hintergrund); null = nicht gefunden.</summary>
        Task<ClaudeTarget?> FindClaudeAsync();

        /// <summary>Die Mandanten der Belegdaten (Hintergrund, nur lesend); ohne Belegdaten leer.</summary>
        Task<IReadOnlyList<string>> ClientsAsync();

        /// <summary>Warum Freigaben nicht erreichbar sind (<see cref="ShareGuard.Problems"/>, Hintergrund).</summary>
        Task<IReadOnlyList<string>> ShareProblemsAsync(IReadOnlyList<McpShare> shares);

        /// <summary>Der Ordner des aktiven Panels; null mit <paramref name="whyNot"/> (Listen- oder zip-Tab).</summary>
        string? CurrentFolder(out string? whyNot);

        /// <summary>Ordnerauswahl des Systems; der Pfad oder null.</summary>
        Task<string?> PickFolderAsync();

        /// <summary>Ja/Nein-Rückfrage, Nein ist der Standard; true = <paramref name="yes"/>.</summary>
        Task<bool> ConfirmAsync(string message, string yes, string no);

        /// <summary>Text in die Zwischenablage.</summary>
        Task CopyTextAsync(string text);

        /// <summary>Das Fenster „MCP-Verlauf“ öffnen (ersetzt diese Überlagerung).</summary>
        void OpenHistory();

        /// <summary>Den ganzen MCP-Verlauf löschen (Hintergrund); Fehler kommen als Ausnahme.</summary>
        Task ClearHistoryAsync();
    }

    /// <summary>
    /// Einstellungen „KI-Programme (MCP)“ als eigene Überlagerung (Konzept 5.6.1; Befehl <c>mcp.settings</c>, Knopf in den Einstellungen):
    /// „MCP-Server erlauben“ (beim ersten Einschalten der Satz, wohin gelesene Daten gehen), Claude Desktop eintragen/austragen (Rückfrage
    /// nennt die Datei; Sicherungskopie; nicht gefunden oder nicht streng lesbar: der Text zum Einfügen), Befehlszeile für Claude Code und
    /// JSON-Eintrag zum Kopieren, Hinweis zum verschobenen portablen Ordner, freigegebene Ordner (Vorgabe „nur lesen“), Belegdaten mit Mandanten
    /// als Häkchenliste (im Hintergrund gelesen), eigene Übersichten über MCP, Verlauf öffnen/leeren. Jede Änderung wird gleich gespeichert
    /// (mcp.json, atomar); der Infobereich liest sie bei der nächsten Anfrage. Ganz per Tastatur: eigene Zugriffstasten, Entf in der Liste, Esc.
    /// </summary>
    public sealed partial class McpSettingsWindow : Overlay
    {
        /// <summary>Eine Zeile der Freigaben.</summary>
        sealed record ShareItem(McpShare Share, string Text)
        {
            public override string ToString() => Text;
        }

        readonly IMcpSettingsHost? _host;
        McpSettings _s = new();
        bool _loaded;
        bool _updating;
        bool _busy;              // Claude Desktop wird gerade geschrieben
        ClaudeTarget? _target;
        ClaudeEntryState? _state;
        IReadOnlyList<string> _clients = [];
        bool _clientsLoaded;

        readonly CheckBox _enable = new() { Content = L.T("MCP-Server e_rlauben") };
        readonly TextBlock _loading = new() { Classes = { @"muted" }, Text = L.T("Einstellungen werden gelesen …") };
        readonly TextBlock _readOnly = new()
        {
            Classes = { @"error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false,
            Text = L.T("Der Einstellungsort ist nicht beschreibbar – Änderungen werden nicht gespeichert."),
        };
        readonly TextBlock _claudeState = new() { TextWrapping = TextWrapping.Wrap, Text = L.T("Claude Desktop wird gesucht …") };
        readonly Button _register = new() { Content = L.T("In Claude Desktop _eintragen") };
        readonly Button _unregister = new() { Content = L.T("_Austragen") };
        readonly TextBlock _snippetHint = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        readonly TextBox _snippet = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, IsVisible = false, MaxHeight = 140, FontFamily = new FontFamily(@"Consolas,Menlo,monospace") };
        readonly Button _copySnippet = new() { Content = L.T("Text zum Einfügen _kopieren"), IsVisible = false };
        readonly TextBox _codeLine = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap };
        readonly Button _copyLine = new() { Content = L.T("Befehls_zeile kopieren") };
        readonly Button _copyJson = new() { Content = L.T("_JSON-Eintrag kopieren") };
        readonly ListBox _shares = new() { MinHeight = 60, MaxHeight = 160 };
        readonly Label _sharesLabel = new() { Content = L.T("Frei_gegebene Ordner") };
        readonly TextBlock _noShares = new() { Classes = { @"muted" }, Text = L.T("Noch kein Ordner freigegeben – ein KI-Programm sieht keine Dateien.") };
        readonly TextBlock _shareProblems = new() { Classes = { @"error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        readonly Button _addPicked = new() { Content = L.T("_Hinzufügen …") };
        readonly Button _addCurrent = new() { Content = L.T("Aktuellen _Ordner hinzufügen") };
        readonly Button _remove = new() { Content = L.T("Ent_fernen") };
        readonly Label _accessLabel = new() { Content = L.T("Rechte des ge_wählten Ordners") };
        readonly ComboBox _access = new() { MinWidth = 260 };
        readonly CheckBox _docs = new() { Content = L.T("_Belegdaten freigeben") };
        readonly TextBlock _clientsState = new() { Classes = { @"muted" }, TextWrapping = TextWrapping.Wrap };
        readonly StackPanel _clientsList = new() { Spacing = 2, Margin = new Thickness(28, 0, 0, 0) };
        readonly CheckBox _overviews = new() { Content = L.T("Eigene Übersichten über MCP anlegen und ändern _lassen") };
        readonly Button _openHistory = new() { Content = L.T("_Verlauf öffnen") };
        readonly Button _clearHistory = new() { Content = L.T("Verlauf leere_n") };
        readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly Button _close = new() { Content = L.T("S_chließen"), Classes = { @"accent" }, MinWidth = 96, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        readonly List<Control> _editors = [];

        public McpSettingsWindow() { }

        public McpSettingsWindow(IMcpSettingsHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Top;
            Margin = new Thickness(0, 16, 0, 16);
            Width = 680;
            AutomationProperties.SetName(this, L.T("KI-Programme (MCP)"));
            Content = Build();

            _codeLine.Text = ClaudeDesktopConfig.ClaudeCodeLine(host.ExePath);
            _snippet.Text = ClaudeDesktopConfig.Snippet(host.ExePath);
            _sharesLabel.Target = _shares;
            // die Liste selbst nimmt den Fokus (Zugriffstaste der Beschriftung) und gibt ihn an die gewählte Zeile weiter (dort wirken ↑/↓, Entf)
            _shares.Focusable = true;
            _shares.GotFocus += (_, e) =>
            {
                if (e.Source == _shares && _shares.SelectedIndex >= 0 && _shares.ContainerFromIndex(_shares.SelectedIndex) is { } row)
                    row.Focus(NavigationMethod.Tab);
            };
            _accessLabel.Target = _access;
            _access.ItemsSource = new[] { L.T("nur lesen"), L.T("lesen und Pläne vorschlagen") };
            AutomationProperties.SetName(_shares, L.T("Freigegebene Ordner"));
            AutomationProperties.SetName(_codeLine, L.T("Befehlszeile für Claude Code"));
            AutomationProperties.SetName(_snippet, L.T("Text zum Einfügen"));
            _editors.AddRange([_enable, _addPicked, _addCurrent, _remove, _access, _docs, _overviews, _shares]);

            _close.Click += (_, _) => Cancel();
            _enable.IsCheckedChanged += (_, _) => _ = OnEnableChangedAsync();
            _register.Click += (_, _) => _ = RegisterAsync();
            _unregister.Click += (_, _) => _ = UnregisterAsync();
            _copySnippet.Click += (_, _) => _ = CopyAsync(_snippet.Text ?? "", L.T("Text zum Einfügen kopiert."));
            _copyLine.Click += (_, _) => _ = CopyAsync(_codeLine.Text ?? "", L.T("Befehlszeile kopiert."));
            _copyJson.Click += (_, _) => _ = CopyAsync(ClaudeDesktopConfig.Snippet(host.ExePath), L.T("JSON-Eintrag kopiert."));
            _addPicked.Click += (_, _) => _ = AddPickedAsync();
            _addCurrent.Click += (_, _) => AddCurrent();
            _remove.Click += (_, _) => RemoveShare();
            _shares.SelectionChanged += (_, _) =>
            {
                if (!_updating) ShowAccess();
            };
            _shares.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.None) return;
                if (_remove.IsEffectivelyEnabled) RemoveShare();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            _access.SelectionChanged += (_, _) => OnAccessChanged();
            _docs.IsCheckedChanged += (_, _) =>
            {
                if (_updating) return;
                bool on = _docs.IsChecked == true;
                Change(s => s.DocsShared = on);
                ShowClients();
            };
            _overviews.IsCheckedChanged += (_, _) =>
            {
                if (_updating) return;
                bool on = _overviews.IsChecked == true;
                Change(s => s.OverviewsByMcp = on);
            };
            _openHistory.Click += (_, _) => host.OpenHistory();
            _clearHistory.Click += (_, _) => _ = ClearHistoryAsync();

            Loading = LoadAsync(host);
            ClaudeLoading = RefreshClaudeAsync();
        }

        // für Tests
        internal Task Loading { get; } = Task.CompletedTask;
        internal Task ClaudeLoading { get; private set; } = Task.CompletedTask;
        internal Task ClientsLoading { get; private set; } = Task.CompletedTask;
        internal Task Working { get; private set; } = Task.CompletedTask;
        internal bool IsReady => _loaded;
        internal McpSettings Current => _s;
        internal CheckBox EnableBox => _enable;
        internal Button RegisterButton => _register;
        internal Button UnregisterButton => _unregister;
        internal Button CopyJsonButton => _copyJson;
        internal Button CopyLineButton => _copyLine;
        internal Button AddCurrentButton => _addCurrent;
        internal Button AddPickedButton => _addPicked;
        internal Button RemoveButton => _remove;
        internal Button OpenHistoryButton => _openHistory;
        internal Button ClearHistoryButton => _clearHistory;
        internal Button CloseButton => _close;
        internal ListBox SharesList => _shares;
        internal ComboBox AccessBox => _access;
        internal CheckBox DocsBox => _docs;
        internal CheckBox OverviewsBox => _overviews;
        internal IReadOnlyList<CheckBox> ClientBoxes => _clientsList.Children.OfType<CheckBox>().ToList();
        internal string ClaudeStateText => _claudeState.Text ?? "";
        internal ClaudeEntryState? ClaudeState => _state;
        internal bool SnippetVisible => _snippet.IsVisible;
        internal string SnippetText => _snippet.Text ?? "";
        internal string SnippetHintText => _snippetHint.Text ?? "";
        internal string CodeLineText => _codeLine.Text ?? "";
        internal string StatusText => _status.Text ?? "";
        internal string ShareProblemsText => _shareProblems.IsVisible ? _shareProblems.Text ?? "" : "";
        internal string ClientsStateText => _clientsState.Text ?? "";
        internal IReadOnlyList<string> ShareTexts => _shares.Items.OfType<ShareItem>().Select(i => i.Text).ToList();

        public override void FocusInitial()
        {
            Control target = _enable.IsEffectivelyEnabled ? _enable : _close;
            if (target.Focus(NavigationMethod.Tab)) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsClosed) target.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }

        Control Build()
        {
            static TextBlock Group(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 2) };
            static TextBlock Muted(string text) => new() { Text = text, Classes = { @"muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap };
            static StackPanel Row(params Control[] c)
            {
                var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                p.Children.AddRange(c);
                return p;
            }

            var accessRow = new Grid { ColumnDefinitions = new ColumnDefinitions(@"220,*") };
            Grid.SetColumn(_access, 1);
            _accessLabel.VerticalAlignment = VerticalAlignment.Center;
            _accessLabel.Padding = new Thickness(0);
            accessRow.Children.Add(_accessLabel);
            accessRow.Children.Add(_access);
            _sharesLabel.Padding = new Thickness(0);

            var body = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 12, 0) };
            body.Children.AddRange(
            [
                _loading,
                _readOnly,
                _enable,
                Muted(L.T("Was ein KI-Programm über ai.TRI liest, geht an den Anbieter dieses Programms (bei Claude Desktop an Anthropic); ai.TRI selbst sendet dabei nichts.")),

                Group(L.T("Claude Desktop")),
                _claudeState,
                Row(_register, _unregister),
                _snippetHint,
                _snippet,
                _copySnippet,

                Group(L.T("Für Claude Code und andere Programme")),
                _codeLine,
                Row(_copyLine, _copyJson),
                Muted(L.T("Der Pfad zur ai.TRI.exe steht in der Konfiguration des KI-Programms. Wird der (portable) Ordner von ai.TRI verschoben, muss der Eintrag neu geschrieben werden – einen veralteten Eintrag in Claude Desktop erkennt ai.TRI beim Start und bietet die Korrektur an.")),

                Group(L.T("Freigaben")),
                _sharesLabel,
                _shares,
                _noShares,
                Row(_addPicked, _addCurrent, _remove),
                accessRow,
                _shareProblems,
                Muted(L.T("Ein KI-Programm sieht nur, was in diesen Ordnern liegt. Ändern kann es nur über Pläne, die Sie bestätigen – nie überschreiben, nie endgültig löschen.")),

                Group(L.T("Belegdaten")),
                _docs,
                _clientsState,
                _clientsList,
                _overviews,
                Muted(L.T("Erst mit mindestens einem angehakten Mandanten sieht ein KI-Programm Belegdaten – nur die dieser Mandanten. Eigene Übersichten wirken nur mit freigegebenen Belegdaten; jede Änderung braucht einen bestätigten Plan.")),

                Group(L.T("Verlauf")),
                Row(_openHistory, _clearHistory),
                Muted(L.T("Jede Anfrage eines KI-Programms steht im Verlauf (ohne Inhalte), zwölf Monate lang.")),
            ]);
            var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Margin = new Thickness(0, 4, 0, 0) };

            var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions(@"*,Auto"), Margin = new Thickness(0, 10, 0, 0) };
            _status.VerticalAlignment = VerticalAlignment.Center;
            _status.Margin = new Thickness(0, 0, 12, 0);
            Grid.SetColumn(_close, 1);
            bottom.Children.Add(_status);
            bottom.Children.Add(_close);

            var grid = new Grid { RowDefinitions = new RowDefinitions(@"Auto,*,Auto") };
            var title = new TextBlock { Text = L.T("KI-Programme (MCP)"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
            Grid.SetRow(scroll, 1);
            Grid.SetRow(bottom, 2);
            grid.Children.Add(title);
            grid.Children.Add(scroll);
            grid.Children.Add(bottom);
            return new Border { Classes = { @"overlay" }, Padding = new Thickness(14, 12), Child = grid };
        }

        // ---- Laden und Speichern ----

        async Task LoadAsync(IMcpSettingsHost host)
        {
            SetEditable(false);
            McpSettings s;
            try { s = McpSettings.Repair(await host.LoadAsync()); }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: dann gelten die Vorgaben (Server aus) – angezeigt, aber nicht gespeichert, solange nichts geändert wird
                Trace.TraceWarning(@"McpSettingsWindow: load " + e.GetType().Name);
                s = new McpSettings();
            }
            if (IsClosed) return;
            _s = s;
            _loaded = true;
            _loading.IsVisible = false;
            _readOnly.IsVisible = !host.CanSave;
            ShowAll();
            SetEditable(host.CanSave);
            // bis eben gesperrt: stand der Fokus deshalb auf „Schließen“ (oder nirgends hier), jetzt auf den Schalter
            if (host.CanSave && (_close.IsFocused || !IsKeyboardFocusWithin)) _enable.Focus(NavigationMethod.Tab);
            RefreshProblems();
            ClientsLoading = LoadClientsAsync(host);
        }

        void SetEditable(bool on)
        {
            foreach (Control c in _editors) c.IsEnabled = on;
            if (on) ShowButtons();
        }

        /// <summary>Ändert die Einstellungen und speichert eine Kopie im Hintergrund.</summary>
        void Change(Action<McpSettings> change)
        {
            if (_host is not { } host || !_loaded) return;
            change(_s);
            Working = SaveAsync(host, Clone(_s));
        }

        static async Task SaveAsync(IMcpSettingsHost host, McpSettings snapshot)
        {
            try { await host.SaveAsync(snapshot); }
            catch (Exception e)
            {
                // der Host meldet selbst; hier nur nicht unbeobachtet lassen
                Trace.TraceWarning(@"McpSettingsWindow: save " + e.GetType().Name);
            }
        }

        static McpSettings Clone(McpSettings s) => new()
        {
            Enabled = s.Enabled,
            Explained = s.Explained,
            Shares = s.Shares.Select(x => new McpShare { Path = x.Path, Name = x.Name, Access = x.Access }).ToList(),
            DocsShared = s.DocsShared,
            Clients = [.. s.Clients],
            OverviewsByMcp = s.OverviewsByMcp,
            ClaudeStaleDeclined = s.ClaudeStaleDeclined,
        };

        void ShowAll()
        {
            bool updating = _updating;
            _updating = true;
            try
            {
                _enable.IsChecked = _s.Enabled;
                _docs.IsChecked = _s.DocsShared;
                _overviews.IsChecked = _s.OverviewsByMcp;
                ShowShares(null);
                ShowClients();
            }
            finally { _updating = updating; }
        }

        // ---- Schalter ----

        /// <summary>„MCP-Server erlauben“: beim ersten Einschalten der Satz, wohin gelesene Daten gehen (Abbrechen: bleibt aus).</summary>
        async Task OnEnableChangedAsync()
        {
            if (_updating || _host is not { } host || !_loaded) return;
            bool on = _enable.IsChecked == true;
            if (on && !_s.Explained)
            {
                bool yes = await host.ConfirmAsync(
                    L.T("Was ein KI-Programm über ai.TRI liest, geht an den Anbieter dieses Programms (bei Claude Desktop an Anthropic); ai.TRI selbst sendet dabei nichts."),
                    L.T("MCP-Server _erlauben"), L.T("Abbrechen"));
                if (IsClosed) return;
                if (!yes)
                {
                    _updating = true;
                    try { _enable.IsChecked = false; }
                    finally { _updating = false; }
                    return;
                }
                Change(s =>
                {
                    s.Explained = true;
                    s.Enabled = true;
                });
                Status(L.T("Der MCP-Server ist erlaubt – KI-Programme sehen nur die Freigaben unten."));
                return;
            }
            Change(s => s.Enabled = on);
            Status(on ? L.T("Der MCP-Server ist erlaubt – KI-Programme sehen nur die Freigaben unten.") : L.T("Der MCP-Server ist ausgeschaltet."));
        }

        /// <summary>Knöpfe nach dem Stand: Claude Desktop (nicht während des Schreibens), Freigabe gewählt, Mandanten erst mit „Belegdaten freigeben“.</summary>
        void ShowButtons()
        {
            bool free = !_busy;
            _register.IsEnabled = free && _state != ClaudeEntryState.Current;
            _unregister.IsEnabled = free && _target != null && _state is ClaudeEntryState.Current or ClaudeEntryState.Stale;
            bool canSave = _host?.CanSave == true && _loaded;
            ShareItem? sel = _shares.SelectedItem as ShareItem;
            _remove.IsEnabled = canSave && sel != null;
            _access.IsEnabled = canSave && sel != null;
            foreach (CheckBox c in _clientsList.Children.OfType<CheckBox>()) c.IsEnabled = canSave && _s.DocsShared;
        }

        // ---- Freigaben ----

        void ShowShares(McpShare? select)
        {
            bool updating = _updating;
            _updating = true;
            try
            {
                McpShare? keep = select ?? (_shares.SelectedItem as ShareItem)?.Share;
                var items = _s.Shares.Select(x => new ShareItem(x, x.Path + @"  ·  " + AccessText(x.Access))).ToList();
                _shares.ItemsSource = items;
                int at = keep == null ? -1 : items.FindIndex(i => ReferenceEquals(i.Share, keep));
                _shares.SelectedIndex = at >= 0 ? at : items.Count > 0 ? 0 : -1;
                _noShares.IsVisible = items.Count == 0;
            }
            finally { _updating = updating; }
            ShowAccess();
        }

        static string AccessText(McpAccess a) => a == McpAccess.Propose ? L.T("lesen und Pläne vorschlagen") : L.T("nur lesen");

        void ShowAccess()
        {
            bool updating = _updating;
            _updating = true;
            try
            {
                _access.SelectedIndex = _shares.SelectedItem is ShareItem item ? (item.Share.Access == McpAccess.Propose ? 1 : 0) : -1;
            }
            finally { _updating = updating; }
            ShowButtons();
        }

        void OnAccessChanged()
        {
            if (_updating || _shares.SelectedItem is not ShareItem item || _access.SelectedIndex < 0) return;
            McpAccess a = _access.SelectedIndex == 1 ? McpAccess.Propose : McpAccess.Read;
            if (item.Share.Access == a) return;
            Change(_ => item.Share.Access = a);
            ShowShares(item.Share);
        }

        void AddCurrent()
        {
            if (_host is not { } host) return;
            string? dir = host.CurrentFolder(out string? whyNot);
            if (dir == null)
            {
                Status(whyNot ?? L.T("Das aktive Panel zeigt keinen Ordner."), error: true);
                return;
            }
            AddShare(dir);
        }

        async Task AddPickedAsync()
        {
            if (_host is not { } host) return;
            string? dir;
            try { dir = await host.PickFolderAsync(); }
            catch (Exception e)
            {
                // die Auswahl des Systems scheiterte: nichts hinzugefügt
                Trace.TraceWarning(@"McpSettingsWindow: pick " + e.GetType().Name);
                dir = null;
            }
            if (dir != null && !IsClosed) AddShare(dir);
            if (!IsClosed) _addPicked.Focus(NavigationMethod.Tab);
        }

        /// <summary>Neue Freigabe „nur lesen“; steht der Ordner schon in der Liste, wird er nur gewählt.</summary>
        void AddShare(string dir)
        {
            if (_host is not { } host || !_loaded || !host.CanSave) return;
            string norm = FsPath.Normalize(dir);
            if (_s.Shares.FirstOrDefault(x => host.Names.Equals(FsPath.Normalize(x.Path), norm)) is { } existing)
            {
                ShowShares(existing);
                Status(L.F("„{0}“ ist schon freigegeben.", existing.Path));
                return;
            }
            var share = new McpShare { Path = dir, Access = McpAccess.Read };
            Change(s => s.Shares.Add(share));
            ShowShares(share);
            Status(L.F("Freigegeben (nur lesen): {0}", dir));
            RefreshProblems();
        }

        void RemoveShare()
        {
            if (_shares.SelectedItem is not ShareItem item) return;
            int at = _s.Shares.IndexOf(item.Share);
            Change(s => s.Shares.Remove(item.Share));
            ShowShares(_s.Shares.Count == 0 ? null : _s.Shares[Math.Min(at, _s.Shares.Count - 1)]);
            Status(L.F("Freigabe entfernt: {0}", item.Share.Path));
            RefreshProblems();
            (_s.Shares.Count > 0 ? (Control)_shares : _addCurrent).Focus(NavigationMethod.Tab);
        }

        int _problemsVersion;

        /// <summary>Nicht erreichbare Freigaben (im Hintergrund geprüft) – nur ein Hinweis, gespeichert wird trotzdem.</summary>
        void RefreshProblems()
        {
            if (_host is not { } host) return;
            int version = ++_problemsVersion;
            List<McpShare> shares = Clone(_s).Shares;
            _ = Task.Run(async () =>
            {
                IReadOnlyList<string> problems;
                try { problems = await host.ShareProblemsAsync(shares); }
                catch (Exception e)
                {
                    // bewusst jede Ausnahme: ohne Prüfung eben kein Hinweis
                    Trace.TraceWarning(@"McpSettingsWindow: problems " + e.GetType().Name);
                    problems = [];
                }
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsClosed || version != _problemsVersion) return;
                    _shareProblems.Text = string.Join("\n", problems);
                    _shareProblems.IsVisible = problems.Count > 0;
                });
            });
        }

        // ---- Belegdaten ----

        async Task LoadClientsAsync(IMcpSettingsHost host)
        {
            _clientsState.Text = L.T("Mandanten werden gelesen …");
            IReadOnlyList<string> clients;
            string? problem = null;
            try { clients = await host.ClientsAsync(); }
            catch (Exception e)
            {
                // bewusst jede Ausnahme (gesperrt, kaputt): die gespeicherten Mandanten bleiben wählbar
                problem = e.Message;
                clients = [];
            }
            if (IsClosed) return;
            _clients = clients;
            _clientsLoaded = true;
            ShowClients();
            if (problem != null) _clientsState.Text = L.F("Die Belegdaten ließen sich nicht lesen: {0}", problem);
        }

        /// <summary>Häkchenliste der Mandanten: die der Belegdaten und die schon freigegebenen (auch wenn es dort keine Belege mehr gibt).</summary>
        void ShowClients()
        {
            List<string> all = _clients.Concat(_s.Clients).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.Create(FileColumns.Culture, ignoreCase: true)).ToList();
            _clientsList.Children.Clear();
            bool updating = _updating;
            _updating = true;
            try
            {
                foreach (string client in all)
                {
                    var box = new CheckBox
                    {
                        Content = client,
                        IsChecked = _s.Clients.Any(c => string.Equals(c.Trim(), client, StringComparison.OrdinalIgnoreCase)),
                    };
                    box.IsCheckedChanged += (_, _) => OnClientChanged(client, box.IsChecked == true);
                    _clientsList.Children.Add(box);
                }
            }
            finally { _updating = updating; }
            _clientsState.Text = !_clientsLoaded ? L.T("Mandanten werden gelesen …")
                : all.Count == 0 ? L.T("Noch keine Mandanten in den Belegdaten.")
                : _s.DocsShared ? L.T("Mandanten, deren Belegdaten KI-Programme sehen:")
                : L.T("Mandanten (erst mit „Belegdaten freigeben“ wählbar):");
            ShowButtons();
        }

        void OnClientChanged(string client, bool on)
        {
            if (_updating) return;
            Change(s =>
            {
                s.Clients.RemoveAll(c => string.Equals(c.Trim(), client, StringComparison.OrdinalIgnoreCase));
                if (on) s.Clients.Add(client);
            });
        }

        // ---- Verlauf ----

        async Task ClearHistoryAsync()
        {
            if (_host is not { } host) return;
            if (!await host.ConfirmAsync(L.T("Den ganzen MCP-Verlauf löschen? Das lässt sich nicht rückgängig machen."), L.T("Verlauf _leeren"), L.T("Abbrechen"))
                || IsClosed) return;
            try
            {
                Task run = host.ClearHistoryAsync();
                Working = run;
                await run;
                if (!IsClosed) Status(L.T("Der MCP-Verlauf ist geleert."));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!IsClosed) Status(L.F("Der Verlauf ließ sich nicht ganz leeren: {0}", e.Message), error: true);
            }
        }

        void Status(string text, bool error = false)
        {
            _status.Text = text;
            _status.Classes.Set(@"error", error);
        }
    }
}
