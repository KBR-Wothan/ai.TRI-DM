using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Aitri.Views
{
    /// <summary>
    /// Vergleichsansicht (Konzept 5.5): eine eigene Ansicht über beiden Panels (kein Tab; die Panels bleiben darunter erhalten). Kopf mit
    /// „Vergleich {links} ↔ {rechts} ({Optionen})“, Stand und Zählern (<see cref="CompareList"/>, ehrlich bei Unvollständigem), Filter
    /// „nur Unterschiede“ (Vorgabe an) und je Zustand, die Liste virtualisiert mit Links · Größe · Geändert · Zustand (Symbol + Text) · Rechts ·
    /// Größe · Geändert · Hinweis. Der Vergleich (<see cref="FolderCompare"/>) läuft im Hintergrund; seine Zeilen kommen laufend über den
    /// UI-Thread (gesammelt, einmal je Durchlauf des Dispatchers).
    /// <para>Tasten (<see cref="HandleKey"/>; solange die Ansicht offen ist, bekommt sie jede Taste vom <see cref="KeyRouter"/>, Befehle der
    /// Panels ruhen): ↑ ↓ Bild↑ Bild↓ Pos1 Ende wählen; → / ← / Enter klappen Ordnerzeilen auf und zu; Tab wechselt die Seite (hervorgehoben);
    /// die Taste von <c>view.file</c> bzw. <c>view.fileBuiltin</c> (Commander F3, Mac Cmd+Y – F27) öffnet die Datei der Seite im Betrachter;
    /// Strg+C (Mac Cmd+C) kopiert die gefilterte Liste als Text; Strg+S (Cmd+S) speichert sie als CSV; Alt+0 schaltet „nur Unterschiede“,
    /// Alt+1 … Alt+9 die Zustände (<see cref="CompareList.FilterStates"/>); Esc bricht einen laufenden Vergleich ab (die Zeilen bleiben) bzw.
    /// schließt die Ansicht.</para>
    /// <para>Kein Datei-Zugriff auf dem UI-Thread (F16): Vergleich, Prüfen, ob die CSV-Datei schon da ist, und Schreiben laufen im Hintergrund;
    /// eine vorhandene Datei wird nur nach Rückfrage (Vorgabe Nein) ersetzt.</para>
    /// </summary>
    public partial class CompareView : UserControl
    {
        const string ActiveClass = @"active", MutedClass = @"muted", FilterClass = @"filter";
        const string ViewCommand = @"view.file", ViewBuiltinCommand = @"view.fileBuiltin";
        const string Columns = @"3*,80,130,190,3*,80,130,150,2*";
        const double RowHeight = 24;

        readonly Dictionary<CompareState, ToggleButton> _filters = new();
        readonly Dispatcher _dispatcher = Dispatcher.UIThread;
        IFileSystem? _fs;
        IUiHost? _ui;
        Func<KeyMap> _keys = () => KeyMap.FromTemplate(KeyMapTemplates.Commander);
        Run? _run;
        CompareList? _list;
        IReadOnlyList<CompareLine> _shown = [];
        int _selected;
        Side _side = Side.Left;
        bool _syncing;
        Task _save = Task.CompletedTask;

        // Angleichen (Task 13)
        const string DangerBrush = @"AitriDangerBackground";
        const string UndoCommand = @"undo.last";
        IPlatform? _platform;
        AppServices? _services;
        Func<string, Task>? _runCommand;
        IReadOnlyList<SyncItem> _items = [];
        readonly Dictionary<CompareRow, SyncItem> _byRow = new(ReferenceEqualityComparer.Instance);
        SyncTemplate _template = SyncTemplate.BothComplete;
        bool _syncRunning;
        SyncJob? _lastSync;

        /// <summary>Ein Lauf des Vergleichs: seine Liste, die noch nicht übernommenen Zeilen (aus dem Hintergrund) und der Abbruch.</summary>
        sealed class Run(CompareList list)
        {
            public readonly CompareList List = list;
            public readonly ConcurrentQueue<IReadOnlyList<CompareRow>> Pending = new();
            public readonly CancellationTokenSource Cts = new();
            public int Entries, Detecting, Posted;
            readonly object _gate = new();
            bool _disposed;

            /// <summary>Bricht den Lauf ab; nach dem Ende (entsorgt) wirkungslos.</summary>
            public void Cancel()
            {
                lock (_gate)
                    if (!_disposed) Cts.Cancel();
            }

            /// <summary>Am Ende des Laufs: der Abbruch wird entsorgt (M5).</summary>
            public void Dispose()
            {
                lock (_gate)
                {
                    _disposed = true;
                    Cts.Dispose();
                }
            }
        }

        sealed class Callback<T>(Action<T> report) : IProgress<T>
        {
            public void Report(T value) => report(value);
        }

        public CompareView()
        {
            InitializeComponent();
            for (int i = 0; i < CompareList.FilterStates.Count; i++)
            {
                CompareState s = CompareList.FilterStates[i];
                var b = new ToggleButton { Focusable = false, IsTabStop = false, IsChecked = true };
                b.Classes.Add(FilterClass);
                ToolTip.SetTip(b, @"Alt+" + (i + 1));
                b.IsCheckedChanged += (_, _) => ApplyFilter(s, b.IsChecked == true);
                _filters[s] = b;
                FilterBar.Children.Add(b);
            }
            OnlyDiffInput.IsCheckedChanged += (_, _) => ApplyFilter(CompareState.Equal, OnlyDiffInput.IsChecked != true);
            CancelButton.Click += (_, _) => CancelRun();
            // beim Freigeben eines Zeilencontainers baut Avalonia die Vorlage auch mit null: dann ein leeres Element
            RowList.ItemTemplate = new FuncDataTemplate<CompareLine?>((line, _) => line == null ? new Panel() : BuildRow(line), supportsRecycling: false);
            RowList.SelectionChanged += (_, _) =>
            {
                if (!_syncing && RowList.SelectedIndex >= 0) _selected = RowList.SelectedIndex;
            };
            RowList.DoubleTapped += (_, _) => Toggle();
        }

        /// <summary>Dateisystem für die Seiten und das Speichern, die geltende Tastenbelegung, die Oberfläche (Meldungen, Dialoge, Betrachter).</summary>
        public void Init(IFileSystem fs, Func<KeyMap> keys, IUiHost ui)
        {
            _fs = fs ?? throw new ArgumentNullException(nameof(fs));
            _keys = keys ?? throw new ArgumentNullException(nameof(keys));
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        }

        /// <summary>
        /// Für das Angleichen: Plattform (Auftrag, Papierkorb), Dienste (Warteschlange, Rückgängig-Journal, Kopier-Einstellungen) und der Weg,
        /// einen Befehl trotz offener Ansicht auszuführen (nur Strg+Z / Cmd+Z → <c>undo.last</c>). Ohne: Angleichen meldet „nicht verfügbar“.
        /// </summary>
        public void InitSync(IPlatform platform, AppServices services, Func<string, Task> runCommand)
        {
            _platform = platform ?? throw new ArgumentNullException(nameof(platform));
            _services = services ?? throw new ArgumentNullException(nameof(services));
            _runCommand = runCommand ?? throw new ArgumentNullException(nameof(runCommand));
        }

        /// <summary>Die Ansicht wurde geschlossen (Esc); das Hauptfenster zeigt die Panels wieder.</summary>
        public event Action? Closed;

        /// <summary>Wie eine Seite gelesen wird (Tests: eine hängende Seite).</summary>
        internal Func<IFileSystem, string, ICompareSide> SideFactory { get; set; } = (fs, root) => new FsCompareSide(fs, root);

        /// <summary>Was die Ansicht zeigt; null, solange sie zu ist.</summary>
        public CompareList? List => _list;

        /// <summary>Die Seite für den Betrachter (Tab wechselt).</summary>
        public Side ActiveSide => _side;

        // für Tests
        internal int SelectedIndex => _shown.Count == 0 ? -1 : _selected;
        internal string TitleText => TitleLine.Text ?? "";
        internal string StatusText => StatusLine.Text ?? "";
        internal string HintText => HintLine.Text ?? "";
        internal bool CancelVisible => CancelButton.IsVisible;
        internal CheckBox OnlyDifferencesBox => OnlyDiffInput;
        internal ToggleButton FilterButton(CompareState s) => _filters[s];
        internal TextBlock SideHeader(Side s) => s == Side.Left ? LeftHead : RightHead;
        internal string RowText(int i) => string.Join(@" | ", CellTexts(_shown[i]));
        internal bool SaveCompleted => _save.IsCompleted;
        internal SyncJob? LastSync => _lastSync;
        internal bool SyncRunning => _syncRunning;
        internal new SyncTemplate Template => _template;

        /// <summary>Zeigt die Ansicht und startet den Vergleich im Hintergrund (ein laufender wird abgebrochen).</summary>
        public void Open(string left, string right, CompareOptions o)
        {
            ArgumentNullException.ThrowIfNull(o);
            if (_fs == null) throw new InvalidOperationException(@"CompareView.Init fehlt");
            LeaveTarget();
            _run?.Cancel();
            var run = _run = new Run(_list = new CompareList(left, right, o));
            _shown = [];
            _selected = 0;
            _side = Side.Left;
            _items = [];
            _byRow.Clear();
            _template = SyncTemplate.BothComplete;
            IsVisible = true;
            _ = RunAsync(run, SideFactory(_fs, left), SideFactory(_fs, right), o);
            Refresh();
        }

        /// <summary>Bricht einen laufenden Vergleich ab; die schon gelieferten Zeilen bleiben.</summary>
        public void CancelRun() => _run?.Cancel();

        /// <summary>Schließt die Ansicht (ein laufender Vergleich wird abgebrochen).</summary>
        public void CloseView()
        {
            if (!IsVisible) return;
            CancelRun();
            _run = null;
            LeaveTarget();
            _list = null;
            IsVisible = false;
            Closed?.Invoke();   // das Hauptfenster gibt den Fokus an die Panels, bevor die Zeilen verschwinden
            _shown = [];
            RowList.ItemsSource = null;
        }

        public void FocusList()
        {
            if (IsVisible) RowList.Focus(NavigationMethod.Tab);
        }

        // ---- Lauf ----

        async Task RunAsync(Run run, ICompareSide left, ICompareSide right, CompareOptions o)
        {
            CompareRunState state;
            IReadOnlyList<CompareRow> sorted;
            string? failure = null;
            try
            {
                IReadOnlyList<CompareRow> all = await FolderCompare.RunAsync(left, right, o,
                    rows =>
                    {
                        run.Pending.Enqueue(rows);
                        Post(run);
                    },
                    new Callback<int>(n =>
                    {
                        Volatile.Write(ref run.Entries, n);
                        Post(run);
                    }),
                    run.Cts.Token, detecting: () =>
                    {
                        Volatile.Write(ref run.Detecting, 1);
                        Post(run);
                    });
                // alle Zeilen: die laufend gelieferten, die noch warten, sind darin enthalten
                run.Pending.Clear();
                state = CompareRunState.Done;
                // sortiert wird im Hintergrund (100.000 Zeilen nicht auf dem UI-Thread, M2)
                sorted = await Task.Run(() => CompareList.Sort(all));
            }
            catch (OperationCanceledException) when (run.Cts.IsCancellationRequested)
            {
                Drain(run);
                state = CompareRunState.Cancelled;
                CompareRow[] kept = run.List.Rows.ToArray();
                sorted = await Task.Run(() => CompareList.Sort(kept));
            }
            catch (Exception x)
            {
                Trace.TraceError(@"Vergleich: " + x);
                Drain(run);
                state = CompareRunState.Failed;
                failure = x.Message;
                CompareRow[] kept = run.List.Rows.ToArray();
                sorted = await Task.Run(() => CompareList.Sort(kept));
            }
            finally
            {
                run.Dispose();
            }
            run.List.Entries = Volatile.Read(ref run.Entries);
            run.List.Finish(state, sorted, failure, sorted: true);
            if (state == CompareRunState.Done && ReferenceEquals(run, _run)) Replan(SyncTemplate.BothComplete);
            if (ReferenceEquals(run, _run)) Refresh();
        }

        /// <summary>Aus dem Hintergrund: einmal je Durchlauf des Dispatchers übernehmen, nicht je Ordner.</summary>
        void Post(Run run)
        {
            if (Interlocked.Exchange(ref run.Posted, 1) != 0) return;
            _dispatcher.Post(() =>
            {
                Volatile.Write(ref run.Posted, 0);
                if (!run.List.IsRunning) return;
                Drain(run);
                if (ReferenceEquals(run, _run)) Refresh();
            }, DispatcherPriority.Background);
        }

        static void Drain(Run run)
        {
            while (run.Pending.TryDequeue(out IReadOnlyList<CompareRow>? rows)) run.List.Add(rows);
            run.List.Entries = Volatile.Read(ref run.Entries);
            if (Volatile.Read(ref run.Detecting) != 0) run.List.SetDetecting();
        }

        // ---- Anzeige ----

        CompareLine? Current => _selected >= 0 && _selected < _shown.Count ? _shown[_selected] : null;

        void Refresh()
        {
            if (_list is not { } list) return;
            TitleLine.Text = _target is { } target ? TargetTitle(target) : list.Title;
            StatusLine.Text = TargetStatus(list) ?? list.Status(FileColumns.Culture);
            CancelButton.IsVisible = list.IsRunning;
            _syncing = true;
            try
            {
                OnlyDiffInput.IsChecked = list.OnlyDifferences;
                OnlyDiffInput.Content = L.F("nur Unterschiede (ohne {0} gleich)", list.CountOf(CompareState.Equal));
                foreach ((CompareState s, ToggleButton b) in _filters)
                {
                    b.IsChecked = list.IsShown(s);
                    b.Content = CompareExport.StateLabel(s) + @" " + list.CountOf(s);
                }
            }
            finally { _syncing = false; }
            IReadOnlyList<CompareLine> lines = list.Lines;
            if (!ReferenceEquals(lines, _shown))
            {
                CompareRow? keep = Current?.Row;
                bool focused = RowList.IsKeyboardFocusWithin;
                _shown = lines;
                _syncing = true;
                try { RowList.ItemsSource = lines; }
                finally { _syncing = false; }
                // der Fokus lag womöglich auf einer Zeile, die es nicht mehr gibt: zurück an die Liste
                if (focused) RowList.Focus(NavigationMethod.Tab);
                if (keep != null)
                {
                    int i = IndexOf(keep);
                    if (i >= 0) _selected = i;
                }
            }
            Select(_selected);
            LeftHead.Classes.Set(ActiveClass, _side == Side.Left);
            RightHead.Classes.Set(ActiveClass, _side == Side.Right);
            HintLine.Text = Hint();
        }

        int IndexOf(CompareRow row)
        {
            for (int i = 0; i < _shown.Count; i++)
                if (ReferenceEquals(_shown[i].Row, row)) return i;
            return -1;
        }

        void Select(int i)
        {
            _selected = _shown.Count == 0 ? 0 : Math.Clamp(i, 0, _shown.Count - 1);
            _syncing = true;
            try { RowList.SelectedIndex = _shown.Count == 0 ? -1 : _selected; }
            finally { _syncing = false; }
            if (_shown.Count > 0) RowList.ScrollIntoView(_selected);
        }

        void ApplyFilter(CompareState s, bool shown)
        {
            if (_syncing || _list is not { } list) return;
            list.SetShown(s, shown);
            Refresh();
        }

        string Hint()
        {
            if (_target != null) return TargetHint();
            return FolderHint();
        }

        string FolderHint()
        {
            KeyMap k = _keys();
            bool mac = k.Template == KeyMapTemplates.Mac;
            Mods cmd = mac ? Mods.Meta : Mods.Ctrl;
            string view = KeyDisplay.First(k, ViewCommand) ?? KeyDisplay.First(k, ViewBuiltinCommand) ?? "–";
            return L.F("↑ ↓ Bild↑ Bild↓ Pos1 Ende: wählen · → ← Eingabe: Ordner auf/zu · Tab: Seite wechseln · {0}: ansehen · {1}: kopieren · {2}: als CSV speichern · {3} … {4}: Filter · Esc: abbrechen bzw. schließen",
                view, new KeyChord(cmd, @"C").Display(KeyDisplay.Mac), new KeyChord(cmd, @"S").Display(KeyDisplay.Mac),
                new KeyChord(Mods.Alt, @"D0").Display(KeyDisplay.Mac), new KeyChord(Mods.Alt, @"D9").Display(KeyDisplay.Mac))
                + @" · " + L.F("Leertaste: Aktion wechseln · {0}: Vorlage ({1}) · {2}: angleichen … · {3}: rückgängig",
                    new KeyChord(cmd, @"T").Display(KeyDisplay.Mac), TemplateText(_template), new KeyChord(cmd, @"Enter").Display(KeyDisplay.Mac),
                    new KeyChord(cmd, @"Z").Display(KeyDisplay.Mac));
        }

        static string TemplateText(SyncTemplate t) => t == SyncTemplate.RightLikeLeft ? L.T("Rechts wie links") : L.T("Beide ergänzen");

        /// <summary>Die Texte der Zellen einer Zeile (Links, Größe, Geändert, Zustand, Rechts, Größe, Geändert, Aktion, Hinweis).</summary>
        string[] CellTexts(CompareLine line)
        {
            CompareRow r = line.Row;
            string marker = line.HasChildren ? (line.Expanded ? @"▾ " : @"▸ ") : "";
            return
            [
                (r.Left != null || r.Right == null ? marker : "") + (r.Left ?? ""), SizeText(r.LeftEntry), DateText(r.LeftEntry),
                CompareExport.StateLabel(r.State),
                (r.Left == null && r.Right != null ? marker : "") + (r.Right ?? ""), SizeText(r.RightEntry), DateText(r.RightEntry),
                Item(r) is { } it ? SyncTexts.Short(it) : "",
                r.Note ?? "",
            ];
        }

        static string SizeText(FileEntry? e) => e == null ? "" : e.IsDir ? L.T("<Ordner>") : Format.Size(e.Size, FileColumns.Culture);

        static string DateText(FileEntry? e) => e == null || e.ModifiedUtc == default ? "" : Format.Date(e.ModifiedUtc, FileColumns.Culture);

        Control BuildRow(CompareLine line)
        {
            string[] cells = CellTexts(line);
            var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse(Columns), MinHeight = RowHeight };
            for (int c = 0; c < cells.Length; c++)
            {
                var t = new TextBlock
                {
                    Text = cells[c],
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(c is 0 or 4 ? 4 + line.Depth * 16 : 4, 0, 4, 0),
                    TextAlignment = c is 1 or 5 ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left,
                };
                if (c == 8) t.Classes.Add(MutedClass);
                if (c == 7 && Item(line.Row) is { } it && SyncTexts.IsDanger(it))
                    t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(DangerBrush));
                Grid.SetColumn(t, c);
                grid.Children.Add(t);
            }
            if (line.Row.Note is { Length: > 0 } note) ToolTip.SetTip(grid, note);
            return grid;
        }

        // ---- Tasten ----

        /// <summary>Eine Taste, solange die Ansicht offen ist (vom <see cref="KeyRouter"/>). True = erledigt.</summary>
        public bool HandleKey(KeyEventArgs e)
        {
            if (!IsVisible || _list is not { } list) return false;
            if (_target != null && HandleTargetKey(e)) return true;
            KeyModifiers m = e.KeyModifiers;
            bool none = m == KeyModifiers.None, cmd = m is KeyModifiers.Control or KeyModifiers.Meta;
            if (none)
                switch (e.Key)
                {
                    case Key.Escape:
                        if (list.IsRunning) CancelRun();
                        else CloseView();
                        return true;
                    case Key.Up: Select(_selected - 1); return true;
                    case Key.Down: Select(_selected + 1); return true;
                    case Key.PageUp: Select(_selected - PageSize); return true;
                    case Key.PageDown: Select(_selected + PageSize); return true;
                    case Key.Home: Select(0); return true;
                    case Key.End: Select(_shown.Count - 1); return true;
                    case Key.Right: Expand(); return true;
                    case Key.Left: Collapse(); return true;
                    case Key.Enter: Toggle(); return true;
                    case Key.Tab: SwitchSide(); return true;
                    case Key.Space: CycleAction(back: false); return true;
                }
            if (m == KeyModifiers.Shift && e.Key == Key.Tab)
            {
                SwitchSide();
                return true;
            }
            if (IsViewKey(e))
            {
                _ = OpenViewerAsync();
                return true;
            }
            if (cmd && e.Key == Key.C)
            {
                _ = CopyAsync();
                return true;
            }
            if (cmd && e.Key == Key.S)
            {
                if (_save.IsCompleted) _save = SaveAsync();
                return true;
            }
            if (m == KeyModifiers.Shift && e.Key == Key.Space)
            {
                CycleAction(back: true);
                return true;
            }
            if (cmd && e.Key is Key.Enter or Key.Return)
            {
                _ = SyncAsync();
                return true;
            }
            if (cmd && e.Key == Key.T)
            {
                ToggleTemplate();
                return true;
            }
            if (cmd && e.Key == Key.Z)
            {
                _ = UndoAsync();
                return true;
            }
            if (m == KeyModifiers.Alt && Digit(e.Key) is { } d)
            {
                ToggleFilter(d);
                return true;
            }
            return false;
        }

        int PageSize => Math.Max(1, (int)(RowList.Bounds.Height / RowHeight) - 1);

        bool IsViewKey(KeyEventArgs e)
        {
            if (AvaloniaKeys.ToChord(e) is not { } chord) return false;
            KeyMap k = _keys();
            return k.Effective(ViewCommand).Contains(chord) || k.Effective(ViewBuiltinCommand).Contains(chord);
        }

        static int? Digit(Key k) => k switch
        {
            >= Key.D0 and <= Key.D9 => k - Key.D0,
            >= Key.NumPad0 and <= Key.NumPad9 => k - Key.NumPad0,
            _ => null,
        };

        void ToggleFilter(int d)
        {
            if (d == 0) OnlyDiffInput.IsChecked = OnlyDiffInput.IsChecked != true;
            else if (d <= CompareList.FilterStates.Count && _filters[CompareList.FilterStates[d - 1]] is { } b) b.IsChecked = b.IsChecked != true;
        }

        void Expand()
        {
            if (Current is not { } line || !line.HasChildren) return;
            if (!line.Expanded)
            {
                _list!.SetExpanded(line.Row, true);
                Refresh();
            }
            else Select(_selected + 1);
        }

        void Collapse()
        {
            if (Current is not { } line) return;
            if (line.Expanded)
            {
                _list!.SetExpanded(line.Row, false);
                Refresh();
                return;
            }
            for (int i = _selected - 1; i >= 0 && line.Depth > 0; i--)
                if (_shown[i].Depth == line.Depth - 1)
                {
                    Select(i);
                    return;
                }
        }

        void Toggle()
        {
            if (Current is not { HasChildren: true } line) return;
            _list!.SetExpanded(line.Row, !line.Expanded);
            Refresh();
        }

        void SwitchSide()
        {
            _side = _side == Side.Left ? Side.Right : Side.Left;
            Refresh();
        }

        // ---- Angleichen (Konzept 5.6) ----

        SyncItem? Item(CompareRow row) => _byRow.TryGetValue(row, out SyncItem? it) ? it : null;

        /// <summary>Plant alle Zeilen neu nach der Vorlage (nach einem vollständigen Vergleich, beim Wechsel der Vorlage, nach dem Angleichen).</summary>
        void Replan(SyncTemplate t)
        {
            _template = t;
            _byRow.Clear();
            _items = _list is { State: CompareRunState.Done } list ? SyncPlanner.Plan(list.Rows, t) : [];
            foreach (SyncItem it in _items) _byRow.TryAdd(it.Row, it);
            Rerender();
        }

        /// <summary>Die sichtbaren Zeilen neu zeichnen (die Aktion einer Zeile hat sich geändert); Auswahl und Fokus bleiben.</summary>
        void Rerender()
        {
            if (_shown.Count > 0) _shown = [.. _shown];   // eine Kopie: Refresh setzt die Zeilen neu
            Refresh();
        }

        /// <summary>Was das Angleichen gerade nicht erlaubt (Lauf, Auftrag, nicht verfügbar); null = geht.</summary>
        string? SyncWhyNot()
        {
            if (_platform == null || _services?.Queue == null) return L.T("Angleichen ist hier nicht verfügbar.");
            if (_syncRunning) return L.T("Das Angleichen läuft noch.");
            if (_list is not { State: CompareRunState.Done }) return L.T("Angleichen geht erst nach einem vollständig gelaufenen Vergleich.");
            return null;
        }

        /// <summary>Leertaste (rückwärts Umschalt+Leertaste): die nächste erlaubte Aktion der gewählten Zeile; bei einem Ordner auch für seinen Inhalt.</summary>
        void CycleAction(bool back)
        {
            if (_ui == null || Current is not { } line) return;
            if (SyncWhyNot() is { } why)
            {
                _ui.Notify(why);
                return;
            }
            if (Item(line.Row) is not { } it) return;
            SyncAction next = SyncPlanner.Next(it.Row, it.Action, back);
            if (next == it.Action)
            {
                _ui.Notify(L.T("Für diese Zeile gibt es keine andere Aktion."));
                return;
            }
            SyncPlanner.SetAction(it, next);
            Rerender();
        }

        /// <summary>Strg+T (Cmd+T): Vorlage „Beide ergänzen“ ↔ „Rechts wie links“ (Spiegeln, löscht rechts); plant alle Zeilen neu.</summary>
        void ToggleTemplate()
        {
            if (_ui == null) return;
            if (SyncWhyNot() is { } why)
            {
                _ui.Notify(why);
                return;
            }
            Replan(_template == SyncTemplate.BothComplete ? SyncTemplate.RightLikeLeft : SyncTemplate.BothComplete);
            _ui.Notify(_template == SyncTemplate.RightLikeLeft
                ? L.T("Vorlage „Rechts wie links“: rechts wird wie links – was nur rechts liegt, wird dort gelöscht (in den Papierkorb).")
                : L.T("Vorlage „Beide ergänzen“: es wird nur kopiert, nichts gelöscht."));
        }

        /// <summary>
        /// Strg+Eingabe (Cmd+Eingabe): Zähler im Hintergrund (Papierkorb je Ziel, F16), Vorschau, dann ein Auftrag „Angleichen“ in der
        /// Warteschlange. Angeglichen werden nur die Zeilen, die der Filter zeigt (Ausgeblendetes bleibt, wie es ist). Danach werden die
        /// betroffenen Zeilen im Hintergrund neu bestimmt (<see cref="SyncRefresh"/>); übersprungene tragen ihren Grund.
        /// </summary>
        async Task SyncAsync()
        {
            if (_ui == null || _fs == null) return;
            if (SyncWhyNot() is { } why)
            {
                _ui.Notify(why);
                return;
            }
            IUiHost ui = _ui;
            CompareList list = _list!;
            IPlatform platform = _platform!;
            AppServices services = _services!;
            IReadOnlyList<SyncItem> items = SyncPlanner.Effective(_items, r => list.IsShown(r.State));
            if (items.All(i => i.Action == SyncAction.Ignore))
            {
                ui.Notify(L.T("Nichts anzugleichen – alle sichtbaren Zeilen stehen auf „nichts tun“."));
                return;
            }
            _syncRunning = true;
            try
            {
                int hidden = SyncPlanner.HiddenCount(_items, r => list.IsShown(r.State));
                SyncSummary summary = await Task.Run(() => SyncPlanner.Summarize(items, list.LeftRoot, list.RightRoot, platform.Shell.CanRecycle)) with { Hidden = hidden };
                if (!ReferenceEquals(list, _list)) return;
                if (!await ui.ConfirmSyncAsync(summary, items))
                {
                    ui.Notify(L.T("Angleichen abgebrochen – nichts verändert."));
                    return;
                }
                var job = new SyncJob(platform, list.LeftRoot, list.RightRoot, items, services.Undo, services.Settings.Copy.Clone(),
                    permanentConfirmed: summary.NotUndoableItems);
                _lastSync = job;
                services.Queue!.Enqueue(job);
                await job.Completion;
                IFileSystem fs = _fs;
                var replaced = new Dictionary<CompareRow, CompareRow?>(ReferenceEqualityComparer.Instance);
                IReadOnlyList<CompareRow> rows = list.Rows.ToArray();
                IReadOnlyList<CompareRow> fresh = await Task.Run(() => CompareList.Sort(SyncRefresh.Rebuild(rows, items, job,
                    SideFactory(fs, list.LeftRoot), SideFactory(fs, list.RightRoot), list.Options, replaced)));
                if (ReferenceEquals(list, _list))
                {
                    list.Replace(fresh, replaced, sorted: true);
                    Replan(_template);
                }
                int skipped = job.Skipped.Count;
                ui.Notify(job.State == JobState.Cancelled ? L.F("Angleichen abgebrochen: {0} übersprungen", skipped)
                    : job.State == JobState.Failed ? L.F("Angleichen gescheitert: {0}", job.Issues.LastOrDefault()?.Message ?? "")
                    : skipped == 0 ? L.T("Angleichen fertig.") : L.F("Angleichen fertig: {0} übersprungen (Grund in der Spalte „Hinweis“)", skipped),
                    error: job.State is JobState.Failed);
            }
            catch (Exception x)
            {
                Trace.TraceError(@"Angleichen: " + x);
                ui.Notify(L.F("Angleichen gescheitert: {0}", x.Message), error: true);
            }
            finally
            {
                _syncRunning = false;
                FocusList();
            }
        }

        /// <summary>
        /// Strg+Z (Cmd+Z) in der Ansicht: der Befehl <c>undo.last</c> (Rückfrage wie sonst). War es die Aktion des letzten Angleichens, vergleicht
        /// die Ansicht danach neu – die Zeilen stimmen sonst nicht mehr.
        /// </summary>
        async Task UndoAsync()
        {
            if (_runCommand == null || _ui == null) return;
            if (_syncRunning)
            {
                _ui.Notify(L.T("Das Angleichen läuft noch."));
                return;
            }
            try
            {
                await _runCommand(UndoCommand);
                if (_lastSync?.UndoActionId is not Guid id || _services?.Queue is not { } queue || _list is not { } list) return;
                UndoJob? undo = queue.Jobs.OfType<UndoJob>().LastOrDefault(j => j.Action.Id == id);
                if (undo == null) return;
                await undo.Completion;
                if (ReferenceEquals(list, _list) && IsVisible) Open(list.LeftRoot, list.RightRoot, list.Options);
            }
            catch (Exception x)
            {
                Trace.TraceError(@"Vergleich, Rückgängig: " + x);
                _ui.Notify(x.Message, error: true);
            }
        }

        // ---- Betrachter, Kopieren, Speichern ----

        /// <summary>Die Datei der gewählten Seite im Betrachter; N/P blättern durch die sichtbaren Dateien dieser Seite.</summary>
        async Task OpenViewerAsync()
        {
            if (_ui == null || _list is not { } list || Current is not { } cur) return;
            Side side = _side;
            (string? rel, FileEntry? entry) = Of(cur.Row, side);
            if (rel == null || entry == null)
            {
                _ui.Notify(L.T("Auf dieser Seite gibt es den Eintrag nicht."));
                return;
            }
            if (cur.Row.IsFolder || entry.IsDir)
            {
                _ui.Notify(L.T("Ordner lassen sich nicht ansehen."));
                return;
            }
            string root = side == Side.Left ? list.LeftRoot : list.RightRoot;
            var files = new List<string>();
            int index = 0;
            foreach (CompareLine line in _shown)
            {
                (string? r, FileEntry? e) = Of(line.Row, side);
                if (r == null || e == null || line.Row.IsFolder || e.IsDir) continue;
                if (ReferenceEquals(line, cur)) index = files.Count;
                files.Add(FsPath.Combine(root, r));
            }
            try { await _ui.OpenViewerAsync(files, index); }
            catch (Exception x)
            {
                Trace.TraceError(@"Vergleich, Betrachter: " + x);
                _ui.Notify(x.Message, error: true);
            }
        }

        static (string? Rel, FileEntry? Entry) Of(CompareRow r, Side side)
            => side == Side.Left ? (r.Left, r.LeftEntry) : (r.Right, r.RightEntry);

        /// <summary>Strg+C: die gefilterte Liste (samt zugeklappter Kindzeilen) als Text in die Zwischenablage.</summary>
        async Task CopyAsync()
        {
            if (_ui == null || _list is not { } list) return;
            IReadOnlyList<CompareRow> rows = list.Filtered();
            try
            {
                // der Text entsteht im Hintergrund (100.000 Zeilen, M2)
                var (text, count) = await Task.Run(() => (CompareExport.ToText(rows), CompareExport.Flatten(rows).Count()));
                await _ui.CopyTextAsync(text);
                _ui.Notify(L.F("Vergleich kopiert: {0} Zeilen", count));
            }
            catch (Exception x)
            {
                // die Zwischenablage kann von einem anderen Programm gesperrt sein; der Grund kommt in die Meldungszeile
                _ui.Notify(x.Message, error: true);
            }
        }

        /// <summary>
        /// Strg+S: Speicherort abfragen (Vorschlag „Vergleich-yyyyMMdd-HHmm.csv“ im linken Ordner, nur Textprüfung), dann im Hintergrund prüfen,
        /// ob es die Datei schon gibt – wenn ja, Rückfrage (Vorgabe Nein) –, und schreiben (UTF-8 mit BOM). Nie still überschrieben: ohne Ja wird
        /// nur neu angelegt, und taucht die Datei inzwischen auf, scheitert das mit Meldung.
        /// </summary>
        async Task SaveAsync()
        {
            if (_ui == null || _fs == null || _list is not { } list) return;
            IUiHost ui = _ui;
            IFileSystem fs = _fs;
            try
            {
                // Zielvergleich: die Seiten sind keine Ordner – Vorschlag im Ordner des aktiven Panels
                string folder = _target != null ? _activeFolder() ?? "" : list.LeftRoot;
                string proposed = folder.Length > 0 ? FsPath.Combine(folder, CompareExport.ProposedFileName(DateTime.Now)) : CompareExport.ProposedFileName(DateTime.Now);
                if (await ui.AskNameAsync(L.T("Vergleich als CSV speichern"), proposed, CompareExport.TargetWhyNot) is not { } answer) return;
                string path = answer.Trim();
                IReadOnlyList<CompareRow> rows = list.Filtered();
                bool exists = await Task.Run(() => fs.Stat(path) != null);
                if (exists && !await ui.ConfirmAsync(L.F("„{0}“ gibt es schon. Ersetzen?", path), L.T("_Ersetzen"), L.T("Abbrechen"), yesIsDefault: false))
                    return;
                // erst in eine Teildatei, dann an den Zielnamen: scheitert das Schreiben, bleibt die alte Datei (M3)
                await Task.Run(() => CompareExport.SaveCsv(fs, path, rows, replace: exists));
                ui.Notify(L.F("Vergleich gespeichert: {0}", path));
            }
            catch (Exception x)
            {
                Trace.TraceWarning(@"Vergleich, CSV: " + x);
                ui.Notify(L.F("Speichern gescheitert: {0}", x.Message), error: true);
            }
            finally
            {
                FocusList();
            }
        }
    }
}
