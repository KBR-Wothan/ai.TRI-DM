using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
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
    /// </summary>
    public partial class MultiRenameDialog : Overlay
    {
        static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(150);
        const string ErrorClass = "error", MutedClass = "muted";
        const int MaxStart = 999_999_999, MaxStep = 9_999_999, MaxDigits = 20;

        /// <summary>Eine Zeile der Vorschau; bleibt über alle Neuberechnungen dieselbe, nur <see cref="Row"/> wechselt.</summary>
        sealed class RowVm
        {
            public RowVm(RenameItem item)
            {
                Item = item;
                OldName = FsPath.Name(item.Path);
            }

            public RenameItem Item { get; }
            public string OldName { get; }
            public RenameRow? Row { get; set; }
            public bool Overridden { get; set; }
            public bool Editing { get; set; }
            public TextBox? EditBox { get; set; }
            public event Action? Changed;
            public void Raise() => Changed?.Invoke();
        }

        readonly CancellationTokenSource _closed = new();
        readonly List<RowVm> _vms = new();
        Dictionary<string, string> _overrides = new();
        IReadOnlyList<RenameItem> _items = Array.Empty<RenameItem>();
        IFileSystem? _fs;
        Func<string, bool> _exists = _ => false;
        RenameTemplateStore? _store;
        IReadOnlyList<(string Name, RenameOptions Options)> _templates = Array.Empty<(string, RenameOptions)>();
        string _dateFormat = new RenameOptions().DateFormat, _timeFormat = new RenameOptions().TimeFormat;   // keine Felder dafür: aus Vorlagen erhalten
        IReadOnlyList<RenameRow> _rows = Array.Empty<RenameRow>();
        RowVm? _editing;
        TextBox? _lastBox;
        string? _inputError;
        int _gen, _applied, _conflicts, _changed;
        bool _running, _wantExecute, _ready, _busy;
        long _shownAt;   // Zeitpunkt des Erscheinens (Stopwatch); 0 = noch nicht gezeigt

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _shownAt = Stopwatch.GetTimestamp();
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
            PreviewList.ItemTemplate = new FuncDataTemplate<RowVm>((vm, _) => vm == null ? null : BuildRow(vm));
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
            AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);
            _ = Result.ContinueWith(_ => _closed.Cancel(), TaskScheduler.Default);   // Rechnen und Vorlagen enden mit dem Dialog
        }

        /// <param name="items">Die Einträge in Panelreihenfolge (alle aus einem Ordner).</param>
        /// <param name="fs">Für die Namensprüfung (nur Text, kein Zugriff auf den Datenträger).</param>
        /// <param name="exists">Gibt es den Zielpfad (Ordner + neuer Name) schon? Aus der Liste des Panels, ohne Dateisystem; wird auf dem
        /// Thread-Pool gerufen.</param>
        /// <param name="store">Gespeicherte Vorlagen; null = keine.</param>
        public MultiRenameDialog(IReadOnlyList<RenameItem> items, IFileSystem fs, Func<string, bool> exists, RenameTemplateStore? store) : this()
        {
            _items = items;
            _fs = fs;
            _exists = exists;
            _store = store;
            _overrides = new Dictionary<string, string>(fs.NameComparer);
            foreach (RenameItem item in items) _vms.Add(new RowVm(item));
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
            if (store == null) TemplateButtons.IsEnabled = false;
            else _ = LoadTemplatesAsync();
        }

        // für Tests
        internal IReadOnlyList<RenameRow> Rows => _rows;
        internal string[] NewNames => _rows.Select(r => r.NewName).ToArray();
        /// <summary>Die Vorschau gehört zur aktuellen Eingabe (nichts mehr in Arbeit).</summary>
        internal bool PreviewCurrent => _ready && _inputError == null && _applied == _gen;
        /// <summary>Die Sperre für Enter/„Umbenennen“ nach dem Erscheinen ist vorbei.</summary>
        internal bool GuardOver => _shownAt != 0 && Stopwatch.GetElapsedTime(_shownAt) >= PromptInputGuard;
        internal int ConflictCount => _conflicts;
        internal string Status => StatusBlock.Text ?? "";
        internal IReadOnlyList<string> TemplateNames => _templates.Select(t => t.Name).ToArray();
        internal TextBox? EditBox => _editing?.EditBox;
        /// <summary>Wie viele Zellen der Liste rot sind (Konflikte).</summary>
        internal int RedCells => PreviewList.GetVisualDescendants().OfType<TextBlock>().Count(t => t.Classes.Contains(ErrorClass));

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

        /// <summary>Die Regel aus den Feldern; null (und <see cref="_inputError"/>) bei einer ungültigen Zahl im Zähler.</summary>
        RenameOptions? ReadOptions()
        {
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
            if (ReadOptions() != null) Schedule();   // eine ungültige Zahl: nicht rechnen, nicht ausführbar, Meldung
            else _gen++;
            RefreshStatus();
        }

        /// <summary>Vorschau soll neu berechnet werden (gedrosselt); mehrere Änderungen innerhalb der Wartezeit zählen einmal.</summary>
        void Schedule()
        {
            _gen++;
            if (_running || IsClosed) return;
            _running = true;
            _ = PreviewLoopAsync(first: _applied == 0 && _rows.Count == 0 && _gen == 1);
        }

        async Task PreviewLoopAsync(bool first)
        {
            try
            {
                IFileSystem fs = _fs!;
                while (!IsClosed && _applied != _gen)
                {
                    if (!first) await Task.Delay(PreviewDelay, _closed.Token);
                    first = false;
                    int gen = _gen;
                    RenameOptions? options = ReadOptions();
                    if (options == null)   // eine Zahl wurde ungültig, während gewartet wurde
                    {
                        RefreshStatus();
                        return;
                    }
                    var overrides = new Dictionary<string, string>(_overrides, fs.NameComparer);
                    var items = _items;
                    var exists = _exists;
                    IReadOnlyList<RenameRow> rows = await Task.Run(() => RenamePreview.Build(items, options, fs, exists, overrides), _closed.Token);
                    if (gen == _gen && !IsClosed) Apply(rows, gen);   // ein veraltetes Ergebnis wird verworfen, die Schleife rechnet neu
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: die Vorschau darf den Dialog nie mitreißen; der Nutzer sieht die Meldung
                Trace.TraceWarning("MultiRenameDialog: Vorschau: " + ex.GetType().Name + ": " + ex.Message);
                if (!IsClosed) SetStatus(L.F("Die Vorschau konnte nicht berechnet werden: {0}", ex.Message), error: true);
            }
            finally
            {
                _running = false;
            }
        }

        void Apply(IReadOnlyList<RenameRow> rows, int gen)
        {
            _rows = rows;
            _applied = gen;
            _conflicts = rows.Count(r => IsConflict(r.State));
            _changed = rows.Count(r => r.State == RenameState.Ok);
            for (int i = 0; i < _vms.Count && i < rows.Count; i++)
            {
                _vms[i].Row = rows[i];
                _vms[i].Raise();
            }
            RefreshStatus();
            if (!_wantExecute) return;
            _wantExecute = false;
            TryExecute();
        }

        static bool IsConflict(RenameState s) => s is RenameState.Invalid or RenameState.Duplicate or RenameState.Exists;

        /// <summary>Zeigt den Stand der Vorschau (Fehler der Zahlen, Konflikte, Anzahl) und schaltet „Umbenennen“ entsprechend.</summary>
        void RefreshStatus()
        {
            ExecuteButton.IsEnabled = _inputError == null && _conflicts == 0 && _changed > 0;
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
            StatusBlock.Classes.Set(ErrorClass, error);
        }

        /// <summary>Enter / „Umbenennen“: nur eine zur Eingabe passende Vorschau ohne Konflikte wird geliefert.</summary>
        void TryExecute()
        {
            if (_busy || IsClosed) return;
            if (_shownAt != 0 && Stopwatch.GetElapsedTime(_shownAt) < PromptInputGuard) return;   // ein doppeltes Strg+M oder Enter bestätigt nie eine Vorschau, die noch niemand gesehen hat
            if (_inputError == null && _applied != _gen)
            {
                _wantExecute = true;   // die neue Vorschau abwarten, nie die alte ausführen
                return;
            }
            RefreshStatus();
            if (_inputError != null || _conflicts > 0 || _changed == 0) return;
            Close(_rows);
        }

        // ---- Zeilen und Bearbeiten von Hand ----

        Control BuildRow(RowVm vm)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,240"), Background = Brushes.Transparent };
            var old = new TextBlock { Text = vm.OldName, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var neu = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var edit = new TextBox { MinHeight = 0, Padding = new Thickness(4, 1), IsVisible = false, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
            edit.Classes.Add("inlinerename");
            AutomationProperties.SetName(edit, L.T("Neuer Name"));
            var state = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var cell = new Grid { Background = Brushes.Transparent, Children = { neu, edit } };
            Grid.SetColumn(cell, 1);
            Grid.SetColumn(state, 2);
            grid.Children.Add(old);
            grid.Children.Add(cell);
            grid.Children.Add(state);
            cell.DoubleTapped += (_, e) =>
            {
                PreviewList.SelectedItem = vm;
                BeginEdit(vm);
                e.Handled = true;
            };
            edit.LostFocus += (_, _) =>
            {
                if (vm.Editing && ReferenceEquals(vm.EditBox, edit)) CommitEdit(vm, edit.Text ?? "", refocus: false);   // Klick woandershin übernimmt wie Enter
            };

            void Sync()
            {
                RenameRow? r = vm.Row;
                bool conflict = r != null && IsConflict(r.State);
                neu.Text = r?.NewName ?? "";
                neu.Classes.Set(ErrorClass, conflict);
                neu.Classes.Set(MutedClass, r?.State == RenameState.Unchanged);
                old.Classes.Set(MutedClass, r?.State == RenameState.Unchanged);
                state.Classes.Set(ErrorClass, conflict);
                state.Classes.Set(MutedClass, r?.State == RenameState.Unchanged);
                state.Text = r == null ? "" : conflict ? r.Message ?? r.State.ToString()
                    : r.State == RenameState.Unchanged ? L.T("unverändert")
                    : vm.Overridden ? L.T("von Hand geändert") : L.T("wird umbenannt");
                ToolTip.SetTip(state, state.Text);
                bool showEdit = vm.Editing;
                neu.IsVisible = !showEdit;
                if (showEdit == edit.IsVisible) return;
                edit.IsVisible = showEdit;
                if (!showEdit) return;
                edit.Text = r?.NewName ?? vm.OldName;
                vm.EditBox = edit;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!vm.Editing || !ReferenceEquals(vm.EditBox, edit)) return;
                    edit.Focus(NavigationMethod.Tab);
                    edit.SelectAll();
                }, DispatcherPriority.Input);
            }

            grid.AttachedToVisualTree += (_, _) =>
            {
                vm.Changed += Sync;
                Sync();
            };
            grid.DetachedFromVisualTree += (_, _) => vm.Changed -= Sync;
            Sync();
            return grid;
        }

        void BeginEdit(RowVm vm)
        {
            if (_editing != null && !ReferenceEquals(_editing, vm)) CommitEdit(_editing, _editing.EditBox?.Text ?? "", refocus: false);
            _editing = vm;
            vm.Editing = true;
            vm.Raise();
        }

        void BeginEditSelected()
        {
            if (_vms.Count == 0) return;
            if (PreviewList.SelectedItem is not RowVm vm)
            {
                vm = _vms[0];
                PreviewList.SelectedItem = vm;
            }
            BeginEdit(vm);
        }

        /// <summary>Übernimmt den Namen von Hand; leer nimmt die Zeile wieder in die Regel zurück.</summary>
        void CommitEdit(RowVm vm, string text, bool refocus = true)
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
            if (ReadOptions() != null) Schedule();
            else _gen++;
        }

        void CancelEdit(RowVm vm)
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
                    // Knöpfe und aufgeklappte Auswahlen behandeln Enter selbst
                    if (e.Source is Button and not CheckBox or ComboBoxItem || e.Source is ComboBox { IsDropDownOpen: true }) return;
                    TryExecute();
                    e.Handled = true;
                    break;
                case Key.Escape:
                    if (!inEdit) return;
                    CancelEdit(_editing!);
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
            _dateFormat = o.DateFormat;
            _timeFormat = o.TimeFormat;
            _ready = true;
            OnRuleChanged();
            SetStatus(L.F("Vorlage „{0}“ geladen.", name), error: false);
        }
    }
}
