using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Aitri.Reports
{
    /// <summary>
    /// Formular einer eigenen Übersicht (Konzept Stand 5, 5.5) mit allen Bausteinen: Name, Beschreibung, Belegtypen (Häkchenliste),
    /// Mandanten, Zeitraum (von/bis, „letzte n Jahre“), Filterzeilen (Feld · Vergleich · Wert(e)), Darstellung, Spalten bzw. Gruppierung
    /// (bis 2) bzw. Zeilen/Spalten der Kreuztabelle, Kennzahlen, Sortierung, Summen. Die Felder kommen aus <see cref="OverviewFields.All"/>
    /// mit Anzeigenamen; Unbekanntes aus einer Datei bleibt sichtbar („(unbekannt)“) statt still zu verschwinden. Fehler aus
    /// <see cref="CustomOverviews.Validate"/> stehen am Baustein, Speichern ist dann mit Grund gesperrt. Rechts die Vorschau: sie rechnet im
    /// Hintergrund auf den geladenen Daten, gedrosselt (höchstens alle 300 ms, <see cref="PreviewThrottle{T}"/>). Speichern läuft im
    /// Hintergrund über <see cref="OverviewStore.Save"/>; wurde die Übersicht inzwischen anders geändert, sagt das Formular es und bietet
    /// „Neu laden“. Alles per Tastatur (Tab-Reihenfolge, Zugriffstasten – bei Filtern, Spalten, Kennzahlen und Sortierung springt die
    /// Zugriffstaste in die erste Zeile bzw. legt sie an, wenn es noch keine gibt); Esc fragt bei ungespeicherten Änderungen. Ergebnis über
    /// <see cref="Window.Closed"/>: <see cref="Saved"/> (null = nichts gespeichert). Die Bausteine stehen in OverviewEditorWindow.Blocks.cs,
    /// die Vorschau in OverviewEditorWindow.Preview.cs.
    /// </summary>
    public sealed partial class OverviewEditorWindow : Window
    {
        /// <summary>Herkunft der Änderungen aus diesem Fenster im Verlauf der eigenen Übersichten.</summary>
        public const string Origin = @"ai.TRI";

        readonly ITasksWindowHost _host;
        readonly OverviewStore? _store;
        readonly CancellationTokenSource _closed = new();
        readonly TextBlock _heading = new() { FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly TextBlock _saveReason = new() { TextWrapping = TextWrapping.Wrap, Classes = { "error" } };
        readonly Button _saveButton = new() { Content = L.T("_Speichern"), Classes = { "accent" } };
        readonly Button _reloadButton = new() { Content = L.T("Neu _laden"), IsVisible = false };
        readonly Button _cancelButton = new() { Content = L.T("_Abbrechen") };
        string? _oldName;
        DateTime? _expected;
        string _clean = "";
        readonly Control _form;
        IInputElement? _focusBeforeSaving;
        bool _allowClose, _isClosed, _asking, _saving, _loading;
        IReadOnlyList<string> _errors = [];

        /// <param name="host">Belegdaten (für die Vorschau, wenn <paramref name="data"/> fehlt), Speicher der eigenen Übersichten, Tastenbelegung.</param>
        /// <param name="start">Die Beschreibung zum Bearbeiten (eine eigene Kopie – das Formular ändert sie nicht).</param>
        /// <param name="oldName">Der gespeicherte Name; null = neue Übersicht (auch eine Kopie).</param>
        /// <param name="expectedChangedUtc"><see cref="StoredOverview.ChangedUtc"/> beim Öffnen – Speichern lehnt ab, wenn die Datei inzwischen anders ist.</param>
        /// <param name="data">Die schon geladenen Belegdaten (Vorschau ohne erneutes Lesen); null = im Hintergrund lesen.</param>
        /// <param name="client">Mandant der Vorschau (wie im Übersichtsfenster gewählt); null = alle.</param>
        public OverviewEditorWindow(ITasksWindowHost host, OverviewDef start, string? oldName, DateTime? expectedChangedUtc,
            Overviews.Data? data = null, string? client = null)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            ArgumentNullException.ThrowIfNull(start);
            _store = host.Overviews;
            _oldName = oldName;
            _expected = expectedChangedUtc;
            _data = data;
            _client = client;
            _preview = new PreviewThrottle<OverviewResult>(PreviewDelay, () => _isClosed, _closed.Token, Snapshot, ApplyPreview, PreviewWaiting, PreviewFailed);

            Width = 1280;
            Height = 820;
            MinWidth = 760;
            MinHeight = 480;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;

            _fields = FieldChoices();
            _form = BuildForm();
            Control preview = BuildPreview();
            _saveButton.Click += (_, _) => _ = SaveAsync();
            _reloadButton.Click += (_, _) => _ = ReloadAsync();
            _cancelButton.Click += (_, _) => _ = CloseAsync();

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(_saveButton);
            buttons.Children.Add(_reloadButton);
            buttons.Children.Add(_cancelButton);
            var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(buttons, Dock.Right);
            bottom.Children.Add(buttons);
            var texts = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 12, 0) };
            texts.Children.Add(_saveReason);
            texts.Children.Add(_status);
            texts.Children.Add(new TextBlock
            {
                Text = L.F("Tab: weiter · Alt+unterstrichener Buchstabe: zum Baustein · {0}: speichern · Esc: schließen (fragt bei Änderungen)",
                    new KeyChord(Mac ? Mods.Meta : Mods.Ctrl, @"S").Display(KeyDisplay.Mac)),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Classes = { "muted" },
            });
            bottom.Children.Add(texts);
            DockPanel.SetDock(bottom, Dock.Bottom);

            var columns = new Grid { ColumnDefinitions = new ColumnDefinitions(@"5*,12,6*") };
            Grid.SetColumn(_form, 0);
            Grid.SetColumn(preview, 2);
            columns.Children.Add(_form);
            columns.Children.Add(preview);

            var root = new DockPanel { Margin = new Thickness(12) };
            DockPanel.SetDock(_heading, Dock.Top);
            _heading.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(_heading);
            root.Children.Add(bottom);
            root.Children.Add(columns);
            Content = root;

            Fill(start);
            UpdateHeading();
            MarkClean();
            Revalidate();

            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            Opened += (_, _) =>
            {
                _nameBox.Focus(NavigationMethod.Tab);
                _nameBox.SelectAll();
            };
            Closing += OnClosing;
            Closed += (_, _) =>
            {
                _isClosed = true;
                _closed.Cancel();
            };
            if (_data == null) _ = LoadDataAsync();
            _preview.Schedule();
        }

        /// <summary>Der gespeicherte Stand (Verlaufseintrag), wenn das Formular gespeichert hat; null = nichts gespeichert. Ergebnis des Fensters.</summary>
        public OverviewChange? Saved { get; private set; }

        // ---- für Tests ----

        internal bool Dirty => !string.Equals(OverviewStore.Serialize(Pull()), _clean, StringComparison.Ordinal);
        internal bool Idle => !_saving && !_loading && !_asking && _preview.Current;
        internal string Status => _status.Text ?? "";
        /// <summary>Wird gerade gespeichert bzw. neu geladen (das Formular ist dann gesperrt)?</summary>
        internal bool Saving => _saving;
        internal string SaveReason => _saveReason.Text ?? "";
        internal IReadOnlyList<string> Errors => _errors;
        internal Button SaveButton => _saveButton;
        internal Button ReloadButton => _reloadButton;
        internal Button CancelButton => _cancelButton;
        internal string Heading => _heading.Text ?? "";
        /// <summary>Die Beschreibung, wie sie gerade im Formular steht.</summary>
        internal OverviewDef Current => Pull();

        bool Mac => _host.Services.Keys.Template == KeyMapTemplates.Mac;

        void UpdateHeading()
        {
            _heading.Text = _oldName == null ? L.T("Neue eigene Übersicht") : L.F("Eigene Übersicht „{0}“ bearbeiten", _oldName);
            Title = _heading.Text;
            AutomationProperties.SetName(this, _heading.Text);
        }

        void MarkClean() => _clean = OverviewStore.Serialize(Pull());

        void ShowStatus(string text, bool error)
        {
            _status.Text = text;
            _status.Classes.Set("error", error);
        }

        /// <summary>Etwas im Formular hat sich geändert: Bausteine sichtbar machen, prüfen, die Vorschau neu rechnen lassen.</summary>
        void Changed()
        {
            if (_filling) return;
            UpdateSections();
            Revalidate();
            _preview.Schedule();
        }

        // ---------- Prüfen ----------

        /// <summary>
        /// Prüft die Beschreibung (<see cref="CustomOverviews.Validate"/> und was das Formular selbst nicht übernehmen kann) und ordnet jeden
        /// Fehler dem Baustein zu, an dem er entsteht: er verschwindet, wenn nur dieser Baustein neutral ist. Der Rest steht bei der Darstellung.
        /// </summary>
        void Revalidate()
        {
            OverviewDef d = Pull();
            var left = new List<string>(CustomOverviews.Validate(d));
            var all = new List<string>(left);
            string? years = LastYearsError();
            if (years != null) all.Add(years);
            var sections = new (TextBlock Block, Action<OverviewDef> Neutral)[]
            {
                (_nameErr, x => x.Name = @"X"),
                (_descErr, x => x.Description = ""),
                (_typesErr, x => x.Types = []),
                (_periodErr, x => x.Period = new OverviewPeriod()),
                (_filtersErr, x => x.Filters = []),
                (_measuresErr, x => x.Measures = x.Layout is OverviewLayout.Grouped or OverviewLayout.Crosstab ? [new OverviewMeasure { Fn = MeasureFn.Count }] : []),
                (_sortErr, x => x.Sort = []),
            };
            foreach ((TextBlock block, Action<OverviewDef> neutral) in sections)
            {
                OverviewDef copy = Clone(d);
                neutral(copy);
                IReadOnlyList<string> rest = CustomOverviews.Validate(copy);
                List<string> mine = [.. left.Where(e => !rest.Contains(e))];
                left.RemoveAll(mine.Contains);
                if (ReferenceEquals(block, _periodErr) && years != null) mine.Add(years);
                ShowErrors(block, mine);
            }
            ShowErrors(_layoutErr, left);
            _nameBox.Classes.Set(@"invalid", _nameErr.IsVisible);
            _descBox.Classes.Set(@"invalid", _descErr.IsVisible);
            foreach (TextBox t in new[] { _fromBox, _toBox, _lastYearsBox }) t.Classes.Set(@"invalid", _periodErr.IsVisible);
            _errors = all;
            UpdateSaveButton();
        }

        static void ShowErrors(TextBlock block, IReadOnlyList<string> errors)
        {
            block.Text = string.Join("\n", errors);
            block.IsVisible = errors.Count > 0;
        }

        static OverviewDef Clone(OverviewDef d) => OverviewStore.Parse(OverviewStore.Serialize(d), out _) ?? new OverviewDef();

        void UpdateSaveButton()
        {
            string? reason = _store == null ? L.T("Eigene Übersichten lassen sich hier nicht speichern (kein Einstellungsort zum Schreiben).")
                : _errors.Count == 0 ? null
                : L.F("Speichern gesperrt: {0}", _errors[0]) + (_errors.Count > 1 ? " " + L.F("(und {0} weitere)", _errors.Count - 1) : "");
            _saveReason.Text = reason ?? "";
            _saveReason.IsVisible = reason != null;
            _saveButton.IsEnabled = reason == null && !_saving;
            ToolTip.SetTip(_saveButton, reason);
            AutomationProperties.SetHelpText(_saveButton, reason ?? "");
        }

        // ---------- Tasten, Schließen ----------

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled) return;
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                if (this.GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsDropDownOpen)) return;   // Esc schließt zuerst die Auswahlliste
                e.Handled = true;
                _ = CloseAsync();
            }
            else if (e.Key == Key.S && e.KeyModifiers == (Mac ? KeyModifiers.Meta : KeyModifiers.Control))
            {
                e.Handled = true;
                _ = SaveAsync();
            }
        }

        /// <summary>Schließen über die Titelleiste: mit ungespeicherten Änderungen erst fragen; während des Speicherns nicht.</summary>
        void OnClosing(object? sender, WindowClosingEventArgs e)
        {
            if (_allowClose || e.CloseReason != WindowCloseReason.WindowClosing) return;
            if (_saving)
            {
                e.Cancel = true;
                return;
            }
            if (!Dirty) return;
            e.Cancel = true;
            _ = CloseAsync();
        }

        /// <summary>Esc, „Abbrechen“, Titelleiste: mit ungespeicherten Änderungen erst fragen (Standard: zurück ins Formular).</summary>
        async Task CloseAsync()
        {
            if (_saving || _asking || _isClosed) return;
            if (Dirty)
            {
                bool discard = await AskAsync(L.T("Die Änderungen an der Übersicht sind nicht gespeichert.") + "\n" + L.T("Schließen und die Änderungen verwerfen?"),
                    L.T("_Verwerfen"), L.T("_Zurück"));
                if (!discard || _isClosed) return;
            }
            _allowClose = true;
            Close();
        }

        async Task<bool> AskAsync(string message, string yes, string no)
        {
            _asking = true;
            try
            {
                return await ConfirmDialog.AskAsync(this, message, yes, no, yesIsDefault: false);
            }
            finally
            {
                _asking = false;
            }
        }

        // ---------- Speichern, Neu laden ----------

        /// <summary>
        /// Während gespeichert bzw. neu geladen wird (die Sperre des Speichers kann bis 15 s warten), lässt sich das Formular nicht ändern –
        /// sonst ginge, was in dieser Zeit getippt wird, mit dem Schließen nach dem Speichern still verloren. Danach (bei Fehler) wieder
        /// bedienbar, der Fokus kommt zurück.
        /// </summary>
        void SetSaving(bool on, string? text = null)
        {
            _saving = on;
            if (on)
            {
                _focusBeforeSaving = FocusManager?.GetFocusedElement();
                if (text != null) ShowStatus(text, error: false);
            }
            _form.IsEnabled = !on;
            _cancelButton.IsEnabled = !on;
            UpdateSaveButton();
            if (!on && _focusBeforeSaving is InputElement back && back.IsEffectivelyEnabled && back.IsEffectivelyVisible) back.Focus(NavigationMethod.Tab);
            if (!on) _focusBeforeSaving = null;
        }

        async Task SaveAsync()
        {
            if (_saving || _asking || _isClosed || _store is not { } store) return;
            Revalidate();
            if (_errors.Count > 0)
            {
                ShowStatus(_saveReason.Text ?? "", error: true);
                return;
            }
            OverviewDef def = Pull();
            string? old = _oldName;
            DateTime? expected = _expected;
            SetSaving(true, L.T("Wird gespeichert …"));
            try
            {
                Saved = await Task.Run(() => store.Save(def, old, Origin, expected));
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme (auch eine Zeitgrenze der Sperre): das Formular bleibt offen, nichts geht verloren, der Grund steht da
                bool conflict = OverviewStore.IsConflict(e);
                ShowStatus(conflict ? e.Message + " " + L.T("„Neu laden“ holt die gespeicherte Fassung ins Formular – die Änderungen hier gehen dabei verloren.")
                    : L.F("Nicht gespeichert: {0}", e.Message), error: true);
                _reloadButton.IsVisible = conflict;
                return;
            }
            finally
            {
                SetSaving(false);
            }
            _allowClose = true;
            Close();
        }

        /// <summary>
        /// „Neu laden“ nach „inzwischen geändert“: die gespeicherte Fassung ins Formular (nach Rückfrage, wenn das Formular Änderungen hat);
        /// gibt es sie nicht mehr, bleibt das Formular und Speichern legt sie neu an.
        /// </summary>
        async Task ReloadAsync()
        {
            if (_saving || _asking || _isClosed || _store is not { } store) return;
            if (Dirty && !await AskAsync(L.T("Neu laden ersetzt das Formular durch die gespeicherte Fassung – die Änderungen hier gehen verloren."),
                    L.T("Neu _laden"), L.T("_Zurück")))
                return;
            SetSaving(true, L.T("Wird neu geladen …"));
            IReadOnlyList<StoredOverview> all;
            try
            {
                all = await Task.Run(store.LoadAll);
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: das Formular bleibt, wie es ist
                ShowStatus(L.F("Neu laden ging nicht: {0}", e.Message), error: true);
                return;
            }
            finally
            {
                SetSaving(false);
            }
            if (_isClosed) return;
            string? name = _oldName?.Trim();
            StoredOverview? found = name == null ? null
                : all.FirstOrDefault(s => s.Def != null && string.Equals(s.Def.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
            if (found?.Def is { } def)
            {
                Fill(def);
                _oldName = def.Name.Trim();
                _expected = found.ChangedUtc;
                MarkClean();
                ShowStatus(L.T("Neu geladen: das Formular zeigt die gespeicherte Fassung."), error: false);
            }
            else
            {
                _oldName = null;
                _expected = null;
                ShowStatus(L.T("Die Übersicht gibt es nicht mehr – Speichern legt sie neu an."), error: false);
            }
            _reloadButton.IsVisible = false;
            UpdateHeading();
            Revalidate();
            _preview.Schedule();
        }
    }
}
