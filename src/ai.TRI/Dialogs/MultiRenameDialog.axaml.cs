using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Mehrfach-Umbenennen (Strg+M, <see cref="IUiHost.AskMultiRenameAsync"/>): oben die Regel – Namen- und Endungsvorlage mit Bausteinknöpfen
    /// (fügen an der Einfügemarke des zuletzt benutzten Felds ein), Zähler, Suchen/Ersetzen (Text oder regulärer Ausdruck, mit/ohne Beachtung
    /// der Schreibweise), Schreibweise und gespeicherte Vorlagen (Laden, Speichern, Löschen) –, darunter die Vorschau Alt → Neu → Zustand
    /// (virtualisiert). Konflikte sind rot und nennen den Grund. In „Neu“ lässt sich jede Zeile von Hand ändern (F2 oder Doppelklick; Enter
    /// übernimmt, Esc verwirft, leer = zurück zur Vorlage); solche Namen gelten über Änderungen der Regel hinaus.
    /// <para>Die Vorschau wird gedrosselt (150 ms) auf dem Thread-Pool neu berechnet (reine Rechnung, <see cref="RenamePreview"/>, ohne
    /// Dateisystem: ob ein Name im Ordner schon vergeben ist, sagt die Namensliste des Panels); ein veraltetes Ergebnis überschreibt nie ein
    /// neueres. Enter (oder „Umbenennen“) liefert die Vorschau nur ohne Konflikte und nur, wenn sie zur Eingabe passt – hat sich seit der
    /// letzten Berechnung etwas geändert, wartet es auf die neue. Mit Konflikten bleibt der Dialog offen und nennt die Anzahl. Vorlagen
    /// werden nie auf dem UI-Thread gelesen oder geschrieben. Esc schließt ohne Ergebnis. In der ersten Doppelklickzeit nach dem
    /// Erscheinen führt Enter und „Umbenennen“ nichts aus (<see cref="Overlay.PromptInputGuard"/>); getippt werden kann sofort.</para>
    /// <para>Mit eingerichteter KI: Muster aus Sprache im Suchfeld und Umbenennen nach Beispiel (MultiRenameDialog.Ki.cs) sowie die Quelle
    /// „Aus dem Inhalt (KI)“ (MultiRenameDialog.Content.cs).</para>
    /// </summary>
    public partial class MultiRenameDialog : Overlay
    {
        static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(150);
        const int MaxStart = 999_999_999, MaxStep = 9_999_999, MaxDigits = 20;

        /// <summary>
        /// Eine berechnete Vorschau; dazu die Trefferzahl des Suchfelds, wenn ein Muster der KI darin steht, und bei Namen aus dem Inhalt je Zeile
        /// Hinweis, Zustand und Begründung.
        /// </summary>
        sealed record Computed(IReadOnlyList<RenameRow> Rows, (int Hits, int Of)? SearchHits, RowInfo?[]? Info = null);

        readonly CancellationTokenSource _closed = new();
        readonly List<RenameRowVm> _vms = new();
        readonly PreviewThrottle<Computed> _preview;
        Dictionary<string, string> _overrides = new();
        IReadOnlyList<RenameItem> _items = Array.Empty<RenameItem>();
        IFileSystem? _fs;
        Func<string, bool> _exists = _ => false;
        RenameTemplateStore? _store;
        IReadOnlyList<(string Name, RenameOptions Options)> _templates = Array.Empty<(string, RenameOptions)>();
        string _dateFormat = new RenameOptions().DateFormat, _timeFormat = new RenameOptions().TimeFormat;   // keine Felder dafür: aus Vorlagen erhalten
        IReadOnlyList<RenameRow> _rows = Array.Empty<RenameRow>();
        RenameRowVm? _editing;
        TextBox? _lastBox;
        string? _inputError;
        int _conflicts, _changed;
        bool _wantExecute, _ready, _busy;
        long _shownAt;   // Zeitpunkt des Erscheinens (Stopwatch); 0 = noch nicht gezeigt

        /// <summary>
        /// So lange nach dem Erscheinen führen Enter und „Umbenennen“ nichts aus (<see cref="Overlay.PromptInputGuard"/>). Änderbar nur für
        /// Tests, die das Verhalten in und nach der Sperre prüfen, ohne vom Tempo des Rechners abzuhängen.
        /// </summary>
        internal TimeSpan ExecuteGuard { get; set; } = PromptInputGuard;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _shownAt = Stopwatch.GetTimestamp();
            AttachKi();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            DetachKi();
        }

        public MultiRenameDialog()
        {
            InitializeComponent();
            // keine Eingabesperre (sie schluckte das Tippen nach Strg+M): nur das Ausführen ist die ersten Zehntelsekunden gesperrt, siehe TryExecute
            CaseBox.ItemsSource = new[]
            {
                L.T("Unverändert"), L.T("GROSSBUCHSTABEN"), L.T("kleinbuchstaben"), L.T("Erster Buchstabe groß"),
            };
            CaseBox.SelectedIndex = 0;
            PreviewList.ItemTemplate = new FuncDataTemplate<RenameRowVm>((vm, _) => vm == null ? null
                : RenameRowView.Build(vm, v =>
                {
                    PreviewList.SelectedItem = v;
                    BeginEdit(v);
                }, (v, text) => CommitEdit(v, text, refocus: false), ToggleRow));
            _preview = new PreviewThrottle<Computed>(PreviewDelay, () => IsClosed, _closed.Token, Snapshot, Apply, RefreshStatus,
                ex =>
                {
                    Trace.TraceWarning("MultiRenameDialog: Vorschau: " + ex.GetType().Name + ": " + ex.Message);
                    if (!IsClosed) SetStatus(L.F("Die Vorschau konnte nicht berechnet werden: {0}", ex.Message), error: true);
                });
            _lastBox = NameInput;
            NameInput.GotFocus += (_, _) => _lastBox = NameInput;
            ExtInput.GotFocus += (_, _) => _lastBox = ExtInput;

            Wire(TokenNameButton, "[N]");
            Wire(TokenPartButton, "[N1-3]");
            Wire(TokenExtButton, "[E]");
            Wire(TokenCounterButton, "[C]");
            Wire(TokenDateButton, "[D]");
            Wire(TokenTimeButton, "[T]");

            foreach (TextBox box in new[] { NameInput, ExtInput, StartInput, StepInput, DigitsInput, SearchInput, ReplaceInput })
                box.TextChanged += (_, _) => OnRuleChanged();
            RegexBox.IsCheckedChanged += (_, _) => OnRuleChanged();
            MatchCaseBox.IsCheckedChanged += (_, _) => OnRuleChanged();
            CaseBox.SelectionChanged += (_, _) => OnRuleChanged();
            TemplateBox.SelectionChanged += (_, _) =>
            {
                if (TemplateBox.SelectedItem is string name) TemplateNameInput.Text = name;
            };
            LoadButton.Click += (_, _) => LoadTemplate();
            SaveButton.Click += (_, _) => _ = SaveTemplateAsync();
            DeleteButton.Click += (_, _) => _ = DeleteTemplateAsync();
            ExecuteButton.Click += (_, _) => TryExecute();
            CancelButton.Click += (_, _) => Cancel();
            InitKi();
            InitContent();
            AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);
            LayoutUpdated += (_, _) => FitRules();
            _ = Result.ContinueWith(_ => _closed.Cancel(), TaskScheduler.Default);   // Rechnen und Vorlagen enden mit dem Dialog
        }

        /// <summary>Von Hand geänderte Namen oder abgewählte Zeilen gehen bei einem Klick daneben nicht verloren (die Regeln sind nur Einstellungen der Vorschau).</summary>
        protected override bool HasUnsavedChanges => _overrides.Count > 0 || _excluded.Count > 0;

        /// <summary>So hoch bleibt der Regelteil mindestens, auch im sehr niedrigen Fenster.</summary>
        const double MinRuleHeight = 80;

        /// <summary>
        /// Niedriges Fenster: zuerst wird die Vorschau kürzer (bis zu ihrer Mindesthöhe, das macht das Raster), erst dann der Regelteil oben –
        /// er bekommt höchstens die Höhe, bei der Spaltenköpfe, Vorschau in Mindesthöhe, Zustand, Knöpfe und Hilfe noch ins Fenster passen, und
        /// lässt sich dann blättern. Nach jedem Layout neu (Fenstergröße, ein- und ausgeblendete Zeilen unten); gesetzt nur bei einer Änderung.
        /// </summary>
        void FitRules()
        {
            if (Parent is not Control host || host.Bounds.Height <= 0) return;
            double frame = Frame.Padding.Top + Frame.Padding.Bottom + Frame.BorderThickness.Top + Frame.BorderThickness.Bottom;
            // DesiredSize enthält die Ränder der Elemente
            double below = 2 * LayoutGrid.RowSpacing + HeaderRow.DesiredSize.Height + PreviewList.MinHeight + BottomPanel.DesiredSize.Height;
            double max = Math.Max(MinRuleHeight, host.Bounds.Height - Margin.Top - Margin.Bottom - frame - below);
            if (Math.Abs(max - RuleScroll.MaxHeight) > 0.5) RuleScroll.MaxHeight = max;
        }

        /// <param name="items">Die Einträge in Panelreihenfolge (alle aus einem Ordner).</param>
        /// <param name="fs">Für die Namensprüfung (nur Text, kein Zugriff auf den Datenträger).</param>
        /// <param name="exists">Gibt es den Zielpfad (Ordner + neuer Name) schon? Aus der Liste des Panels, ohne Dateisystem; wird auf dem
        /// Thread-Pool gerufen.</param>
        /// <param name="store">Gespeicherte Vorlagen; null = keine.</param>
        /// <param name="ki">Die KI der Oberfläche; null = ohne KI.</param>
        /// <param name="content">Was „Namen aus dem Inhalt“ braucht (Dokumentleser, Benennung); null = ohne diese Quelle.</param>
        public MultiRenameDialog(IReadOnlyList<RenameItem> items, IFileSystem fs, Func<string, bool> exists, RenameTemplateStore? store, KiUi? ki = null,
            ContentNaming? content = null)
            : this()
        {
            _items = items;
            _fs = fs;
            _exists = exists;
            _store = store;
            _ki = ki;
            _content = content;
            _overrides = new Dictionary<string, string>(fs.NameComparer);
            foreach (RenameItem item in items) _vms.Add(new RenameRowVm(item));
            PreviewList.ItemsSource = _vms;
            string dir = items.Count > 0 ? FsPath.Parent(items[0].Path) ?? "" : "";
            SummaryBlock.Text = items.Count == 1 ? L.F("1 Eintrag in {0}", dir) : L.F("{0} Einträge in {1}", items.Count, dir);
            StartInput.Text = "1";
            StepInput.Text = "1";
            DigitsInput.Text = "1";
            NameInput.Text = "[N]";
            ExtInput.Text = "[E]";
            _ready = true;
            OnRuleChanged();
            UpdateKiAvailability();
            if (store == null) TemplateButtons.IsEnabled = false;
            else _ = LoadTemplatesAsync();
        }

        // für Tests
        internal IReadOnlyList<RenameRow> Rows => _rows;
        internal string[] NewNames => _rows.Select(r => r.NewName).ToArray();
        /// <summary>Die Vorschau gehört zur aktuellen Eingabe (nichts mehr in Arbeit).</summary>
        internal bool PreviewCurrent => _ready && _inputError == null && _preview.Current;
        /// <summary>Die Sperre für Enter/„Umbenennen“ nach dem Erscheinen ist vorbei.</summary>
        internal bool GuardOver => _shownAt != 0 && Stopwatch.GetElapsedTime(_shownAt) >= ExecuteGuard;
        internal int ConflictCount => _conflicts;
        internal string Status => StatusBlock.Text ?? "";
        internal IReadOnlyList<string> TemplateNames => _templates.Select(t => t.Name).ToArray();
        internal TextBox? EditBox => _editing?.EditBox;
        /// <summary>Wie viele Zellen der Liste rot sind (Konflikte).</summary>
        internal int RedCells => PreviewList.GetVisualDescendants().OfType<TextBlock>().Count(t => t.Classes.Contains(RenameRowView.ErrorClass));

        /// <summary>Fokus auf die gewählte Zeile der Vorschau (die Liste selbst nimmt keinen Fokus, ihre Zeilen schon).</summary>
        internal void FocusList()
        {
            if (_vms.Count == 0) return;
            int i = Math.Clamp(PreviewList.SelectedIndex, 0, _vms.Count - 1);
            if (PreviewList.SelectedIndex < 0) PreviewList.SelectedIndex = i;
            PreviewList.ContainerFromIndex(i)?.Focus(NavigationMethod.Tab);
        }

        public override void FocusInitial()
        {
            NameInput.Focus(NavigationMethod.Tab);
            NameInput.SelectAll();
        }

        // ---- Bausteine ----

        void Wire(Button button, string token) => button.Click += (_, _) => Insert(token);

        /// <summary>Fügt den Baustein an der Einfügemarke des zuletzt benutzten Felds (Name oder Endung) ein; eine Auswahl wird ersetzt.</summary>
        void Insert(string token)
        {
            TextBox box = _lastBox ?? NameInput;
            string text = box.Text ?? "";
            int start = Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, text.Length);
            int end = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), 0, text.Length);
            box.Text = text.Substring(0, start) + token + text.Substring(end);
            box.Focus(NavigationMethod.Tab);
            box.CaretIndex = start + token.Length;
        }

        // ---- Regel und Vorschau ----

        /// <summary>
        /// Die Regel aus den Feldern; null (und <see cref="_inputError"/>) bei einer ungültigen Zahl im Zähler. Bei Namen aus dem Inhalt die
        /// Regel, die nichts ändert (die Namen kommen als Vorschläge), oder null bei einer fehlerhaften Vorlage der Benennung.
        /// </summary>
        RenameOptions? ReadOptions()
        {
            if (_contentMode) return ReadContentOptions();
            if (!TryNumber(StartInput, 0, MaxStart, out int start) || !TryNumber(StepInput, 0, MaxStep, out int step)
                || !TryNumber(DigitsInput, 1, MaxDigits, out int digits))
            {
                _inputError = L.T("Zähler: Start, Schritt und Stellen müssen ganze Zahlen sein (Stellen 1–20).");
                return null;
            }
            _inputError = null;
            return new RenameOptions
            {
                NameTemplate = NameInput.Text ?? "",
                ExtTemplate = ExtInput.Text ?? "",
                CounterStart = start,
                CounterStep = step,
                CounterDigits = digits,
                Search = SearchInput.Text ?? "",
                Replace = ReplaceInput.Text ?? "",
                UseRegex = RegexBox.IsChecked == true,
                MatchCase = MatchCaseBox.IsChecked == true,
                Case = (CaseMode)Math.Max(0, CaseBox.SelectedIndex),
                DateFormat = _dateFormat,
                TimeFormat = _timeFormat,
            };
        }

        static bool TryNumber(TextBox box, int min, int max, out int value)
            => int.TryParse((box.Text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;

        /// <summary>Eine Eingabe der Regel hat sich geändert: prüfen, Vorschau neu berechnen lassen.</summary>
        void OnRuleChanged()
        {
            if (!_ready) return;
            _wantExecute = false;
            CancelKi();   // eine laufende KI-Anfrage überschriebe die Änderung (R20)
            if (ReadOptions() != null) _preview.Schedule();   // eine ungültige Zahl: nicht rechnen, nicht ausführbar, Meldung
            else _preview.Invalidate();
            RefreshStatus();
        }

        /// <summary>
        /// Die Rechnung zur aktuellen Eingabe (für den Thread-Pool, ohne Dateisystem) – mit Trefferzahl des Suchfelds, wenn ein Muster der KI
        /// darin steht, bzw. mit den Vorschlägen aus dem Inhalt; null bei einer ungültigen Zahl im Zähler oder Vorlage der Benennung.
        /// </summary>
        Func<Computed>? Snapshot()
        {
            RenameOptions? options = ReadOptions();
            if (options == null) return null;
            IFileSystem fs = _fs!;
            var overrides = new Dictionary<string, string>(_overrides, fs.NameComparer);
            var items = _items;
            var exists = _exists;
            if (_contentMode) return ContentSnapshot(options, items, fs, exists, overrides);
            bool hits = _patternActive;
            return () => new Computed(RenamePreview.Build(items, options, fs, exists, overrides),
                hits ? RenamePreview.SearchHits(items, options, overrides) : null);
        }

        /// <summary>Übernimmt eine Vorschau, die zur aktuellen Eingabe passt; wartete Enter darauf, wird jetzt ausgeführt.</summary>
        void Apply(Computed computed)
        {
            IReadOnlyList<RenameRow> rows = computed.Rows;
            ShowSearchHits(computed.SearchHits);
            _rows = rows;
            _conflicts = rows.Count(r => RenameRowView.IsConflict(r.State));
            _changed = rows.Count(r => r.State == RenameState.Ok);
            _info = computed.Info;
            for (int i = 0; i < _vms.Count && i < rows.Count; i++)
            {
                _vms[i].Row = rows[i];
                ApplyInfo(_vms[i], computed.Info?[i]);
                _vms[i].Raise();
            }
            ShowReason();
            RefreshStatus();
            if (!_wantExecute) return;
            _wantExecute = false;
            TryExecute();
        }

        /// <summary>
        /// Zeigt den Stand der Vorschau (Fehler der Zahlen, Konflikte, Anzahl) und schaltet „Umbenennen“ entsprechend – gesperrt auch, solange
        /// auf die KI gewartet wird.
        /// </summary>
        void RefreshStatus()
        {
            ExecuteButton.IsEnabled = _inputError == null && _conflicts == 0 && _changed > 0 && !IsKiWaiting;
            if (_inputError != null) SetStatus(_inputError, error: true);
            else if (_rows.Count == 0) SetStatus("", error: false);
            else if (_conflicts > 0)
                SetStatus(_conflicts == 1 ? L.T("1 Konflikt – erst beheben") : L.F("{0} Konflikte – erst beheben", _conflicts), error: true);
            else if (_changed == 0) SetStatus(L.T("Nichts zu ändern"), error: false);
            else SetStatus(L.F("Umbenannt werden: {0} von {1}", _changed, _rows.Count), error: false);
        }

        void SetStatus(string text, bool error)
        {
            StatusBlock.Text = text;
            StatusBlock.Classes.Set(RenameRowView.ErrorClass, error);
        }

        /// <summary>Enter / „Umbenennen“: nur eine zur Eingabe passende Vorschau ohne Konflikte wird geliefert.</summary>
        void TryExecute()
        {
            if (_busy || IsClosed || IsKiWaiting) return;   // während auf die KI gewartet wird, wird nichts ausgeführt
            if (_shownAt != 0 && Stopwatch.GetElapsedTime(_shownAt) < ExecuteGuard) return;   // ein doppeltes Strg+M oder Enter bestätigt nie eine Vorschau, die noch niemand gesehen hat
            if (_inputError == null && !_preview.Current)
            {
                _wantExecute = true;   // die neue Vorschau abwarten, nie die alte ausführen
                return;
            }
            RefreshStatus();
            if (_inputError != null || _conflicts > 0 || _changed == 0) return;
            if (_contentMode) AdoptNewSenders();   // neue Absender erst jetzt in die Liste
            Close(_rows);
        }

        // ---- Zeilen und Bearbeiten von Hand ----

        void BeginEdit(RenameRowVm vm)
        {
            CancelKi();   // eine späte Antwort nähme dem Bearbeiten Fokus oder Text (R20)
            if (_editing != null && !ReferenceEquals(_editing, vm)) CommitEdit(_editing, _editing.EditBox?.Text ?? "", refocus: false);
            _editing = vm;
            vm.Editing = true;
            vm.Raise();
        }

        void BeginEditSelected()
        {
            if (_vms.Count == 0) return;
            if (PreviewList.SelectedItem is not RenameRowVm vm)
            {
                vm = _vms[0];
                PreviewList.SelectedItem = vm;
            }
            BeginEdit(vm);
        }

        /// <summary>Übernimmt den Namen von Hand; leer nimmt die Zeile wieder in die Regel zurück.</summary>
        void CommitEdit(RenameRowVm vm, string text, bool refocus = true)
        {
            vm.Editing = false;
            if (ReferenceEquals(_editing, vm)) _editing = null;
            string path = vm.Item.Path;
            if (text.Length == 0) _overrides.Remove(path);
            else _overrides[path] = text;
            vm.Overridden = text.Length > 0;
            vm.Raise();
            vm.EditBox = null;
            if (refocus) FocusList();
            _wantExecute = false;
            CancelKi();   // die Beispiele haben sich geändert; ein Muster der KI überschriebe die Eingaben
            UpdateDeriveEnabled();
            if (ReadOptions() != null) _preview.Schedule();
            else _preview.Invalidate();
        }

        void CancelEdit(RenameRowVm vm)
        {
            vm.Editing = false;
            if (ReferenceEquals(_editing, vm)) _editing = null;
            vm.Raise();
            vm.EditBox = null;
            FocusList();
        }

        void OnDialogKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
            bool inEdit = _editing?.EditBox != null && ReferenceEquals(e.Source, _editing.EditBox);
            switch (e.Key)
            {
                case Key.F2:
                    if (inEdit) return;
                    BeginEditSelected();
                    e.Handled = true;
                    break;
                case Key.Enter:
                    if (inEdit)
                    {
                        CommitEdit(_editing!, _editing!.EditBox!.Text ?? "");
                        e.Handled = true;
                        return;
                    }
                    if (ReferenceEquals(e.Source, DescribeInput))   // Enter in der Beschreibung fragt die KI, führt nichts aus
                    {
                        _ = DescribeAsync();
                        e.Handled = true;
                        return;
                    }
                    if (ReferenceEquals(e.Source, HintsInput)) return;   // mehrzeilige Hinweise: Enter ist ein Zeilenumbruch
                    // Knöpfe und aufgeklappte Auswahlen behandeln Enter selbst
                    if (e.Source is Button and not CheckBox or ComboBoxItem || e.Source is ComboBox { IsDropDownOpen: true }) return;
                    TryExecute();
                    e.Handled = true;
                    break;
                case Key.Space:
                    // Namen aus dem Inhalt: Leertaste auf einer Zeile wählt sie ab bzw. wieder an
                    if (!_contentMode || inEdit || !PreviewList.IsKeyboardFocusWithin || PreviewList.SelectedItem is not RenameRowVm row) return;
                    ToggleRow(row);
                    e.Handled = true;
                    break;
                case Key.Escape:
                    if (inEdit) CancelEdit(_editing!);
                    else
                    {
                        // während auf die KI gewartet wird, bricht Esc nur die Anfrage bzw. das Holen der Vorschläge ab
                        bool request = CancelKi(), fetch = CancelFetch();
                        if (!request && !fetch) return;
                    }
                    e.Handled = true;
                    break;
            }
        }

        // ---- Vorlagen ----

        /// <summary>Liest die gespeicherten Vorlagen auf dem Thread-Pool.</summary>
        async Task LoadTemplatesAsync()
        {
            RenameTemplateStore store = _store!;
            try
            {
                var all = await Task.Run(() => store.All());
                if (!IsClosed) ShowTemplates(all, null);
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                if (!IsClosed) SetStatus(L.F("Die Vorlagen konnten nicht gelesen werden: {0}", e.Message), error: true);
            }
        }

        void ShowTemplates(IReadOnlyList<(string Name, RenameOptions Options)> all, string? select)
        {
            _templates = all;
            TemplateBox.ItemsSource = all.Select(t => t.Name).ToArray();
            if (select != null) TemplateBox.SelectedItem = all.Select(t => t.Name).FirstOrDefault(n => string.Equals(n, select, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Speichert die Regel unter dem Namen im Feld (eine gleichnamige Vorlage wird ersetzt).</summary>
        async Task SaveTemplateAsync()
        {
            string name = (TemplateNameInput.Text ?? "").Trim();
            if (name.Length == 0)
            {
                SetStatus(L.T("Bitte einen Namen für die Vorlage angeben."), error: true);
                TemplateNameInput.Focus(NavigationMethod.Tab);
                return;
            }
            RenameOptions? options = ReadOptions();
            if (options == null)
            {
                RefreshStatus();
                return;
            }
            await RunTemplateOpAsync(store =>
            {
                store.Save(name, options);
                return store.All();
            }, name, L.F("Vorlage „{0}“ gespeichert.", name));
        }

        async Task DeleteTemplateAsync()
        {
            string name = (TemplateNameInput.Text ?? "").Trim();
            if (!_templates.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                SetStatus(L.T("Diese Vorlage gibt es nicht."), error: true);
                return;
            }
            await RunTemplateOpAsync(store =>
            {
                store.Delete(name);
                return store.All();
            }, null, L.F("Vorlage „{0}“ gelöscht.", name));
        }

        /// <summary>Ändert die Vorlagen auf dem Thread-Pool, zeigt danach die neue Liste; ein Speicherfehler kommt als Meldung.</summary>
        async Task RunTemplateOpAsync(Func<RenameTemplateStore, IReadOnlyList<(string Name, RenameOptions Options)>> op, string? select, string done)
        {
            if (_busy || _store == null) return;
            _busy = true;
            TemplateButtons.IsEnabled = false;
            RenameTemplateStore store = _store;
            try
            {
                var all = await Task.Run(() => op(store));
                if (IsClosed) return;
                ShowTemplates(all, select);
                SetStatus(done, error: false);
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
            {
                if (!IsClosed) SetStatus(L.F("Die Vorlage konnte nicht gespeichert werden: {0}", e.Message), error: true);
            }
            finally
            {
                _busy = false;
                if (!IsClosed) TemplateButtons.IsEnabled = true;
            }
        }

        /// <summary>Übernimmt die gewählte Vorlage in die Felder (aus dem Speicher, ohne den Datenträger).</summary>
        void LoadTemplate()
        {
            if (TemplateBox.SelectedItem is not string name || _templates.FirstOrDefault(t => t.Name == name).Options is not { } o)
            {
                SetStatus(L.T("Bitte erst eine Vorlage wählen."), error: true);
                return;
            }
            _ready = false;   // erst alle Felder setzen, dann einmal neu rechnen
            FillFields(o);
            _dateFormat = o.DateFormat;
            _timeFormat = o.TimeFormat;
            _ready = true;
            OnRuleChanged();
            SetStatus(L.F("Vorlage „{0}“ geladen.", name), error: false);
        }

        /// <summary>Die Regel in die Felder (ohne die Formate für Datum und Zeit, für die es keine Felder gibt).</summary>
        void FillFields(RenameOptions o)
        {
            NameInput.Text = o.NameTemplate;
            ExtInput.Text = o.ExtTemplate;
            StartInput.Text = o.CounterStart.ToString(CultureInfo.InvariantCulture);
            StepInput.Text = o.CounterStep.ToString(CultureInfo.InvariantCulture);
            DigitsInput.Text = o.CounterDigits.ToString(CultureInfo.InvariantCulture);
            SearchInput.Text = o.Search;
            ReplaceInput.Text = o.Replace;
            RegexBox.IsChecked = o.UseRegex;
            MatchCaseBox.IsChecked = o.MatchCase;
            CaseBox.SelectedIndex = (int)o.Case;
        }
    }
}
