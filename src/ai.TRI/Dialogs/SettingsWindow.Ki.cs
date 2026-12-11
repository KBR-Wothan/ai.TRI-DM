using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Controls;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Dialogs
{
    /// <summary>Verbrauch eines Monats (UTC) je Anbieter und Modell; <see cref="Error"/>: ließ sich nicht lesen (übersetzte Meldung).</summary>
    public sealed record KiUsageMonth(DateTime MonthUtc, IReadOnlyList<(string Provider, string Model, long Requests, long In, long Out, decimal? Cost)> Rows,
        string? Error);

    /// <summary>
    /// Was die Gruppe „KI“ des Einstellungsfensters braucht. Datei- und Netzzugriffe (Schlüssel, Zustimmungen, Verbrauch, Verbindungstest)
    /// laufen dahinter im Hintergrund; gerufen wird auf dem UI-Thread, Fehler melden die Methoden selbst.
    /// </summary>
    public interface IKiSettingsHost
    {
        /// <summary>Eine Kopie der geltenden KI-Einstellungen zum Bearbeiten.</summary>
        KiSettings Current();

        /// <summary>Kann gespeichert werden? Sonst sind die KI-Einstellungen nur anzusehen, und Schlüssel werden nicht gespeichert.</summary>
        bool CanSave { get; }

        /// <summary>Ist für diese Anbieter ein Schlüssel gespeichert?</summary>
        Task<IReadOnlyDictionary<string, bool>> KeysStoredAsync(IReadOnlyList<string> providerIds);

        /// <summary>Bearbeitet: <paramref name="snapshot"/> (danach unverändert) speichern und erst nach dem Speichern übernehmen.</summary>
        void Changed(KiSettings snapshot);

        /// <summary>Anbieter-Dialog (<paramref name="existing"/> null: neuer Anbieter); liefert die Änderung oder null.</summary>
        Task<KiProviderEdit?> EditProviderAsync(KiProviderConfig? existing, bool keyStored, Func<KiProviderKind, string> newId);

        /// <summary>Speichert den Schlüssel des Anbieters in der geschützten Ablage (null: löscht ihn); false = gescheitert (gemeldet).</summary>
        Task<bool> SaveKeyAsync(string providerId, string? key);

        /// <summary>Ja/Nein-Rückfrage, Nein ist der Standard; true = <paramref name="yes"/>.</summary>
        Task<bool> ConfirmAsync(string message, string yes, string no);

        /// <summary>Nimmt die gemerkten Zustimmungen dieser Funktionen zurück und meldet <paramref name="done"/>; false = gescheitert (gemeldet).</summary>
        Task<bool> RevokeAsync(IReadOnlyList<KiFeature> features, string done);

        /// <summary>
        /// Ein Anbieter hat ein anderes Ziel bekommen (Art, Adresse, „lokal“): die gemerkten Zustimmungen aller Funktionen im Fenster zurücknehmen,
        /// ebenso die der Jobs für diesen Anbieter, und bei allen Jobs, deren wirksame Route ihn benutzt (nach <paramref name="settings"/>),
        /// Vorautorisierung weg sowie Zeitplan und Automatik aus; meldet <paramref name="done"/> mit den betroffenen Jobs. false = gescheitert
        /// (gemeldet).
        /// </summary>
        Task<bool> TargetChangedAsync(string providerId, KiSettings settings, string done);

        /// <summary>Verbrauch des laufenden Monats.</summary>
        Task<KiUsageMonth> UsageAsync();
    }

    /// <summary>
    /// Einstellungsfenster, Gruppe „KI“: Liste der Anbieter (hinzufügen, bearbeiten – auch Enter –, entfernen – auch Entf –; der Schlüssel liegt
    /// nur in der geschützten Ablage, die Liste sagt „gespeichert“ oder „fehlt“), je Funktion Anbieter (oder aus), Modell, „jedes Mal fragen“
    /// und „Zustimmung zurücknehmen“ (erst sichtbar, wenn es einen Anbieter gibt), Monatslimit (leer = keins) und der Verbrauch dieses Monats
    /// je Anbieter und Modell. Bearbeitet wird eine Kopie; jede Änderung geht als weitere Kopie an <see cref="IKiSettingsHost.Changed"/>, das
    /// speichert und erst danach übernimmt. Ist der Einstellungsort nicht beschreibbar, ist alles nur anzusehen (mit Hinweis).
    /// </summary>
    public partial class SettingsWindow
    {
        /// <summary>Eine Funktion als Zeile: Name, Anbieter (oder aus), Modell, „jedes Mal fragen“, Zustimmung zurücknehmen.</summary>
        internal sealed record KiRouteRow(KiFeature Feature, Grid Row, TextBlock Name, ComboBox Provider, TextBox Model, CheckBox AskEveryTime, Button Revoke);

        IKiSettingsHost? _kiHost;
        KiSettings _ki = new();
        bool _kiReadOnly;
        readonly Dictionary<string, bool> _kiKeys = new(StringComparer.Ordinal);   // Schlüssel gespeichert? (fehlt: noch nicht ermittelt)
        readonly List<KiRouteRow> _kiRoutes = new();
        readonly List<IReadOnlyList<string>> _kiUsageRows = new();
        KiUsageMonth? _kiUsage;

        // für Tests
        internal IReadOnlyList<string> KiProviderTexts => KiProviderList.Items.Cast<object?>().Select(o => o?.ToString() ?? "").ToList();
        internal IReadOnlyList<KiRouteRow> KiRouteRows => _kiRoutes;
        internal IReadOnlyList<IReadOnlyList<string>> KiUsageRows => _kiUsageRows;

        /// <summary>Gruppe „KI“ einrichten (aus dem Konstruktor, vor <see cref="ShowChoices"/>); Schlüssel und Verbrauch kommen im Hintergrund.</summary>
        void InitKi(IKiSettingsHost host)
        {
            _kiHost = host;
            _ki = host.Current();
            _kiReadOnly = !host.CanSave;
            _groups[@"ki"] = KiGroup;
            KiLimitLabel.Target = KiLimitBox;
            foreach (KiFeature f in Enum.GetValues<KiFeature>()) _kiRoutes.Add(AddRouteRow(f));
            int at = _options.FindIndex(o => o.Id is @"trayAtLogon" or @"place");   // wie gezeigt: nach „Programme“, vor „Jobs“
            _options.InsertRange(at < 0 ? _options.Count : at, new Option[]
            {
                new(@"kiProviders", KiProvidersSection, KiProvidersHeader, KiAddButton, KiGroup),
                new(@"kiRoutes", KiRoutesSection, KiRoutesHeader, _kiRoutes[0].Provider, KiGroup, Shown: () => _ki.Providers.Count > 0),
                new(@"kiLimit", KiLimitRow, KiLimitLabel, KiLimitBox, KiGroup),
                new(@"kiUsage", KiUsageSection, KiUsageHeader, null, KiGroup),
            });

            // lange Zeilen (Adresse, Modell, „lokal – bleibt im eigenen Rechner bzw. Netz“) umbrechen statt abschneiden
            KiProviderList.ItemTemplate = new FuncDataTemplate<string>((text, _) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            KiAddButton.Click += (_, _) => _ = AddProviderAsync();
            KiEditButton.Click += (_, _) => _ = EditProviderAsync();
            KiRemoveButton.Click += (_, _) => _ = RemoveProviderAsync();
            KiProviderList.AddHandler(KeyDownEvent, OnKiListKeyDown, RoutingStrategies.Tunnel);
            KiProviderList.SelectionChanged += (_, _) => ShowKiButtons();
            KiLimitBox.TextChanged += (_, _) => OnKiLimitChanged();

            KiReadOnlyHint.IsVisible = _kiReadOnly;
            KiLimitBox.IsEnabled = !_kiReadOnly;
            _updating = true;
            try { KiLimitBox.Text = _ki.MonthlyLimitUsd?.ToString(FileColumns.Culture) ?? ""; }
            finally { _updating = false; }
            _ = LoadKiKeysAsync();
            _ = LoadKiUsageAsync();
        }

        /// <summary>Anbieterliste, Funktionszeilen und Verbrauch in der eingestellten Sprache, mit der geltenden Wahl.</summary>
        void ShowKi()
        {
            if (_kiHost == null) return;
            bool updating = _updating;
            _updating = true;
            try
            {
                int selected = KiProviderList.SelectedIndex;
                KiProviderList.ItemsSource = _ki.Providers.Select(ProviderText).ToList();
                KiProviderList.SelectedIndex = _ki.Providers.Count == 0 ? -1 : Math.Clamp(selected, 0, _ki.Providers.Count - 1);
                KiNoProvider.IsVisible = _ki.Providers.Count == 0;
                List<string> choices = new[] { L.T("(aus)") }.Concat(_ki.Providers.Select(DisplayName)).ToList();
                foreach (KiRouteRow row in _kiRoutes)
                {
                    string name = KiUi.FeatureName(row.Feature);
                    KiRoute? route = _ki.Routes.GetValueOrDefault(row.Feature);
                    row.Name.Text = name;
                    row.Provider.ItemsSource = choices;
                    row.Provider.SelectedIndex = (route == null ? -1 : _ki.Providers.FindIndex(p => p.Id == route.ProviderId)) + 1;
                    row.Model.Text = route?.Model ?? "";
                    row.AskEveryTime.IsChecked = route?.AskEveryTime == true;
                    row.AskEveryTime.Content = L.T("Jedes Mal fragen");
                    row.Revoke.Content = L.T("Zustimmung zurücknehmen");
                    AutomationProperties.SetName(row.Provider, L.F("Anbieter für {0}", name));
                    AutomationProperties.SetName(row.Model, L.F("Modell für {0}", name));
                    ToolTip.SetTip(row.Model, L.T("Leer: Modell des Anbieters"));
                    ToolTip.SetTip(row.AskEveryTime, L.T("Vor jedem Senden fragen – Läufe ohne Fenster senden dann nichts"));
                    ToolTip.SetTip(row.Revoke, L.T("Die gemerkte Zustimmung vergessen: vor dem nächsten Senden wird wieder gefragt"));
                    ShowModelHint(row);
                    row.Provider.IsEnabled = row.Model.IsEnabled = row.AskEveryTime.IsEnabled = row.Revoke.IsEnabled = !_kiReadOnly;
                }
                ShowKiButtons();
                ShowKiUsage();
            }
            finally { _updating = updating; }
        }

        static string DisplayName(KiProviderConfig p) => p.Name.Length > 0 ? p.Name : p.Id;

        /// <summary>Eine Zeile der Anbieterliste: Name, Art, Adresse, Modell und „lokal“ bzw. ob ein Schlüssel gespeichert ist – nie der Schlüssel.</summary>
        string ProviderText(KiProviderConfig p)
        {
            var parts = new List<string> { DisplayName(p), p.Kind == KiProviderKind.Anthropic ? L.T("Anthropic (Claude)") : L.T("OpenAI-kompatibel") };
            if (p.BaseUrl.Length > 0) parts.Add(p.BaseUrl);
            if (p.DefaultModel.Length > 0) parts.Add(p.DefaultModel);
            parts.Add(p.StaysLocal() ? L.T("lokal – bleibt im eigenen Rechner bzw. Netz")
                : !_kiKeys.TryGetValue(p.Id, out bool stored) ? L.T("Schlüssel wird geprüft …")
                : stored ? L.T("Schlüssel gespeichert")
                : L.T("Schlüssel fehlt"));
            return string.Join(@" · ", parts);
        }

        KiRouteRow AddRouteRow(KiFeature f)
        {
            var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            var provider = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            var model = new TextBox { Width = 200, Margin = new Thickness(0, 0, 8, 4) };
            var ask = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4) };
            var revoke = new Button { VerticalAlignment = VerticalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 4) };
            // Modell, „jedes Mal fragen“ und „Zustimmung zurücknehmen“ passen nicht immer in eine Zeile: der Knopf rückt dann darunter
            var details = new WrapPanel { Orientation = Orientation.Horizontal };
            details.Children.Add(model);
            details.Children.Add(ask);
            details.Children.Add(revoke);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(@"220,*"), RowDefinitions = new RowDefinitions(@"Auto,Auto"), RowSpacing = 4 };
            Grid.SetColumn(provider, 1);
            Grid.SetRow(details, 1);
            Grid.SetColumn(details, 1);
            grid.Children.Add(name);
            grid.Children.Add(provider);
            grid.Children.Add(details);
            var row = new KiRouteRow(f, grid, name, provider, model, ask, revoke);
            // nur echte Änderungen: Ereignisse vom Füllen der Felder (auch verspätete) speichern nichts
            provider.SelectionChanged += (_, _) =>
            {
                int i = provider.SelectedIndex;
                if (i < 0 || i > _ki.Providers.Count) return;
                string id = i == 0 ? "" : _ki.Providers[i - 1].Id;
                if (id == (_ki.Routes.GetValueOrDefault(f)?.ProviderId ?? "")) return;
                KiApply(() =>
                {
                    RouteOf(f).ProviderId = id;
                    ShowModelHint(row);
                });
            };
            model.TextChanged += (_, _) =>
            {
                string m = (model.Text ?? "").Trim();
                if (m != (_ki.Routes.GetValueOrDefault(f)?.Model ?? "")) KiApply(() => RouteOf(f).Model = m);
            };
            ask.IsCheckedChanged += (_, _) =>
            {
                bool on = ask.IsChecked == true;
                if (on != (_ki.Routes.GetValueOrDefault(f)?.AskEveryTime ?? false)) KiApply(() => RouteOf(f).AskEveryTime = on);
            };
            revoke.Click += (_, _) => _ = RevokeAsync(f);
            KiRoutesList.Children.Add(grid);
            return row;
        }

        KiRoute RouteOf(KiFeature f)
        {
            if (!_ki.Routes.TryGetValue(f, out KiRoute? r)) _ki.Routes[f] = r = new KiRoute();
            return r;
        }

        /// <summary>Platzhalter des Modellfelds: das Modell, das ohne Eingabe gilt (Anbieter bzw. Vorgabe).</summary>
        void ShowModelHint(KiRouteRow row)
        {
            KiRoute? r = _ki.Routes.GetValueOrDefault(row.Feature);
            KiProviderConfig? p = r == null ? null : _ki.Providers.Find(x => x.Id == r.ProviderId);
            string model = p == null ? "" : KiService.ModelFor(p, new KiRoute());
            row.Model.PlaceholderText = model.Length > 0 ? model : L.T("Modell");
        }

        /// <summary>Eine Änderung der Gruppe „KI“: an der Kopie vornehmen, dann eine weitere Kopie speichern und übernehmen lassen.</summary>
        void KiApply(Action set)
        {
            if (_updating || _kiReadOnly || _kiHost == null) return;
            set();
            _kiHost.Changed(_ki.Clone());
        }

        void ShowKiButtons()
        {
            bool selected = SelectedProvider() != null;
            KiAddButton.IsEnabled = !_kiReadOnly;
            KiEditButton.IsEnabled = !_kiReadOnly && selected;
            KiRemoveButton.IsEnabled = !_kiReadOnly && selected;
        }

        int? SelectedProvider()
        {
            int i = KiProviderList.SelectedIndex;
            return i >= 0 && i < _ki.Providers.Count ? i : null;
        }

        /// <summary>Enter in der Liste: bearbeiten (schließt nicht die Einstellungen); Entf: entfernen.</summary>
        void OnKiListKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter)
            {
                if (KiEditButton.IsEnabled) _ = EditProviderAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && KiRemoveButton.IsEnabled)
            {
                _ = RemoveProviderAsync();
                e.Handled = true;
            }
        }

        // ---- Anbieter ----

        /// <summary>Id eines neuen Anbieters: Art und ein zufälliger Teil – nie die eines früheren, dessen Zustimmungen sonst wieder gälten.</summary>
        string NewProviderId(KiProviderKind kind)
        {
            string prefix = kind == KiProviderKind.Anthropic ? @"anthropic-" : @"openai-";
            string id;
            do id = prefix + Guid.NewGuid().ToString(@"N")[..8];
            while (_ki.Providers.Any(p => p.Id == id));
            return id;
        }

        async Task AddProviderAsync()
        {
            if (_kiHost == null || _kiReadOnly) return;
            KiProviderEdit? edit = await _kiHost.EditProviderAsync(null, false, NewProviderId);
            if (edit != null) await ApplyProviderAsync(-1, null, edit);
            if (!IsClosed) (_ki.Providers.Count > 0 ? (Control)KiProviderList : KiAddButton).Focus(NavigationMethod.Tab);
        }

        async Task EditProviderAsync()
        {
            if (_kiHost == null || _kiReadOnly || SelectedProvider() is not int i) return;
            KiProviderConfig old = _ki.Providers[i];
            KiProviderEdit? edit = await _kiHost.EditProviderAsync(old.Copy(), _kiKeys.GetValueOrDefault(old.Id), NewProviderId);
            if (edit != null) await ApplyProviderAsync(i, old, edit);
            if (!IsClosed) KiProviderList.Focus(NavigationMethod.Tab);
        }

        /// <summary>
        /// Übernimmt eine Änderung aus dem Anbieter-Dialog. Hat sich bei einem bestehenden Anbieter geändert, wohin die Daten gehen (Art, Adresse,
        /// lokal), werden zuerst die gemerkten Zustimmungen zurückgenommen – im Fenster und die der Jobs für diesen Anbieter; Jobs, die ihn
        /// benutzen, verlieren ihre Vorautorisierung samt Zeitplan und Automatik (<see cref="IKiSettingsHost.TargetChangedAsync"/>) – sonst gälte
        /// eine Zustimmung für einen ganz anderen Dienst; scheitert das, bleibt alles beim Alten. Dann der Schlüssel (nur in der geschützten
        /// Ablage), dann die Einstellungen (gespeichert, dann übernommen).
        /// </summary>
        async Task ApplyProviderAsync(int index, KiProviderConfig? old, KiProviderEdit edit)
        {
            KiProviderConfig c = edit.Config;
            if (old != null && (old.Kind != c.Kind || old.IsLocal != c.IsLocal
                || !string.Equals(old.BaseUrl.Trim().TrimEnd('/'), c.BaseUrl, StringComparison.Ordinal)))
            {
                string done = L.F("{0} wurde geändert: vor dem nächsten Senden wird wieder gefragt.", DisplayName(c));
                if (!await _kiHost!.TargetChangedAsync(old.Id, _ki.Clone(), done)) return;
            }
            if (edit.NewKey != null || edit.RemoveKey)
            {
                if (await _kiHost!.SaveKeyAsync(c.Id, edit.NewKey)) _kiKeys[c.Id] = edit.NewKey != null;
            }
            int at = old == null ? -1 : _ki.Providers.IndexOf(old);
            if (old != null && at < 0) return;   // inzwischen entfernt
            if (at >= 0) _ki.Providers[at] = c;
            else _ki.Providers.Add(c);
            _kiHost!.Changed(_ki.Clone());
            ShowKi();
            Filter();
            KiProviderList.SelectedIndex = at >= 0 ? at : _ki.Providers.Count - 1;
            if (!_kiKeys.ContainsKey(c.Id)) _ = LoadKiKeysAsync();
        }

        async Task RemoveProviderAsync()
        {
            if (_kiHost == null || _kiReadOnly || SelectedProvider() is not int i) return;
            KiProviderConfig p = _ki.Providers[i];
            bool yes = await _kiHost.ConfirmAsync(
                L.F("Anbieter „{0}“ entfernen? Sein Schlüssel wird gelöscht; Funktionen, die ihn nutzen, sind danach aus.", DisplayName(p)),
                L.T("_Entfernen"), L.T("_Behalten"));
            int at = _ki.Providers.IndexOf(p);
            if (yes && at >= 0)
            {
                _ki.Providers.RemoveAt(at);
                foreach (KiRoute r in _ki.Routes.Values)
                    if (r.ProviderId == p.Id) r.ProviderId = "";
                _kiHost.Changed(_ki.Clone());
                bool keyMayExist = !_kiKeys.TryGetValue(p.Id, out bool stored) || stored;
                _kiKeys.Remove(p.Id);
                ShowKi();
                Filter();
                // die Id kommt nie wieder: misslingt das Löschen, bleibt nur ein ungenutzter Eintrag in der Ablage (mit Meldung)
                if (keyMayExist) _ = _kiHost.SaveKeyAsync(p.Id, null);
            }
            if (!IsClosed) (_ki.Providers.Count > 0 ? (Control)KiProviderList : KiAddButton).Focus(NavigationMethod.Tab);
        }

        /// <summary>Für jeden Anbieter im Hintergrund nachsehen, ob ein Schlüssel gespeichert ist; danach die Liste neu.</summary>
        async Task LoadKiKeysAsync()
        {
            if (_kiHost == null || _ki.Providers.Count == 0) return;
            IReadOnlyDictionary<string, bool> keys = await _kiHost.KeysStoredAsync(_ki.Providers.Select(p => p.Id).ToList());
            foreach (var (id, stored) in keys) _kiKeys.TryAdd(id, stored);   // eben gespeichert/gelöscht geht vor
            if (!IsClosed) ShowKi();
        }

        async Task RevokeAsync(KiFeature f)
        {
            if (_kiHost == null || _kiReadOnly) return;
            await _kiHost.RevokeAsync([f], L.F("Zustimmung für „{0}“ zurückgenommen: vor dem nächsten Senden wird wieder gefragt.", KiUi.FeatureName(f)));
        }

        // ---- Monatslimit ----

        /// <summary>Betrag in USD (Komma oder Punkt); leer = kein Limit; Ungültiges wird nicht übernommen, sondern erklärt.</summary>
        void OnKiLimitChanged()
        {
            if (_updating || _kiReadOnly || _kiHost == null) return;
            string text = (KiLimitBox.Text ?? "").Trim();
            decimal? limit;
            if (text.Length == 0) limit = null;
            else if (TryParseUsd(text, out decimal v) && v >= 0) limit = v;
            else
            {
                KiLimitProblem.IsVisible = true;
                return;
            }
            KiLimitProblem.IsVisible = false;
            if (limit == _ki.MonthlyLimitUsd) return;
            KiApply(() => _ki.MonthlyLimitUsd = limit);
        }

        static bool TryParseUsd(string s, out decimal v)
        {
            const NumberStyles style = NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
            return decimal.TryParse(s, style, FileColumns.Culture, out v) || decimal.TryParse(s, style, CultureInfo.InvariantCulture, out v);
        }

        // ---- Verbrauch ----

        async Task LoadKiUsageAsync()
        {
            if (_kiHost == null) return;
            _kiUsage = await _kiHost.UsageAsync();
            if (!IsClosed) ShowKiUsage();
        }

        /// <summary>Verbrauch des Monats: je Anbieter und Modell Anfragen, Tokens und geschätzte Kosten, darunter die Summe.</summary>
        void ShowKiUsage()
        {
            CultureInfo c = FileColumns.Culture;
            KiUsageGrid.Children.Clear();
            KiUsageGrid.RowDefinitions.Clear();
            _kiUsageRows.Clear();
            KiUsageNote.IsVisible = false;
            if (_kiUsage is not { } m)
            {
                KiUsageInfo.Text = L.T("Wird gelesen …");
                return;
            }
            string month = m.MonthUtc.ToString(@"MMMM yyyy", c);
            if (m.Error != null)
            {
                KiUsageInfo.Text = L.F("Der Verbrauch ließ sich nicht lesen: {0}", m.Error);
                return;
            }
            if (m.Rows.Count == 0)
            {
                KiUsageInfo.Text = L.F("{0}: noch keine KI-Anfragen.", month);
                return;
            }
            KiUsageInfo.Text = L.F("{0} – Kosten geschätzt in USD", month);
            string N(long v) => v.ToString(@"N0", c);
            string Cost(decimal? v) => v is decimal d ? d.ToString(@"N2", c) : @"–";
            AddUsageRow([L.T("Anbieter"), L.T("Modell"), L.T("Anfragen"), L.T("Tokens ein"), L.T("Tokens aus"), L.T("Kosten")], header: true);
            foreach (var r in m.Rows)
                AddUsageRow([ProviderName(r.Provider), r.Model, N(r.Requests), N(r.In), N(r.Out), Cost(r.Cost)], header: false);
            decimal? total = m.Rows.Any(r => r.Cost != null) ? m.Rows.Sum(r => r.Cost ?? 0m) : null;
            AddUsageRow([L.T("Summe"), "", N(m.Rows.Sum(r => r.Requests)), N(m.Rows.Sum(r => r.In)), N(m.Rows.Sum(r => r.Out)), Cost(total)], header: true);
            KiUsageNote.IsVisible = m.Rows.Any(r => r.Cost == null);
        }

        string ProviderName(string id) => _ki.Providers.Find(p => p.Id == id) is { } p ? DisplayName(p) : id;

        /// <summary>Eine Zeile der Verbrauchstabelle (Zahlen rechtsbündig); Kopfzeile halbfett und nicht in <see cref="KiUsageRows"/>.</summary>
        void AddUsageRow(string[] cells, bool header)
        {
            int row = KiUsageGrid.RowDefinitions.Count;
            KiUsageGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int col = 0; col < cells.Length; col++)
            {
                var t = new TextBlock
                {
                    Text = cells[col],
                    FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
                    HorizontalAlignment = col >= 2 ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetRow(t, row);
                Grid.SetColumn(t, col);
                KiUsageGrid.Children.Add(t);
            }
            if (!header || row > 0) _kiUsageRows.Add(cells);
        }
    }
}
