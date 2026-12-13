using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Ordner aufräumen, Schritt 2: die Vorschau des geprüften Vorschlags – die Bestätigung, eine zweite Rückfrage gibt es nicht. Kopfzeile
    /// „{0} Dateien in {1} Ordner ({2} neu) · {3} umbenannt · {4} bleiben“; die Liste ist nach Zielordner gruppiert (Kopfzeile je Ordner, „(neu)“
    /// für anzulegende), je Datei Auswahl ☑/☐, Datei, Zielordner, neuer Name und Zustand; Konflikte gewählter Zeilen sind rot mit Grund,
    /// Unverändertes steht grau am Ende und ist nicht wählbar. Alles, was von der KI kommt, erscheint nur bereinigt (<see cref="DisplayText.Visible"/>).
    /// <para>Tasten in der Liste: ↑/↓, Bild↑/↓, Pos1/Ende; Leertaste wählt ab bzw. an; Strg+A (Mac: Cmd+A) wählt alle Zeilen ohne Konflikt; F2 (Mac: Cmd+R) öffnet – auch an unveränderten Zeilen – die
    /// Felder „Zielordner“ und – nur mit Erlaubnis zum Umbenennen – „Neuer Name“ (Enter übernimmt, Esc verwirft). Nach jeder Änderung prüft
    /// <see cref="FolderOrganizer.Check"/> neu (nur Speicher); ein neu eingegebener Ordner wird im Hintergrund gelesen (Wartezeit: „Ausführen“
    /// gesperrt). Enter bzw. „Ausführen“ (Standard, gesperrt mit Grund im Tooltip, solange eine gewählte Zeile einen Konflikt hat) liefert die
    /// Zeilen; Esc bzw. „Abbrechen“ null – nichts geändert. Eingaben gleich nach dem Erscheinen zählen nicht (<see cref="Overlay.PromptInputGuard"/>).</para>
    /// </summary>
    public partial class OrganizePreviewDialog : Overlay
    {
        const string ErrorClass = @"error", MutedClass = @"muted", GroupClass = @"grouptitle";
        const string Checked = @"☑", Unchecked = @"☐";

        readonly CancellationTokenSource _closed = new();
        readonly List<OrganizeRow> _rows = new();
        readonly Dictionary<OrganizeRow, TextBlock[]> _cells = new();
        readonly List<OrganizeRow?> _listed = new();      // je Zeile der Liste die Datei (null = Kopfzeile)
        readonly List<string> _groupTitles = new();
        readonly List<string> _read = new();             // Ordner, die ExistingNames gelesen hat (bzw. gerade liest)
        bool _allowRename;
        IFileSystem? _fs;
        ExistingNames _existing = ExistingNames.Empty;
        Func<IReadOnlyList<string>, CancellationToken, Task<ExistingNames>>? _reread;
        OrganizeRow? _editing;
        string _folderPrefill = "", _namePrefill = "";
        bool _changed;
        int _readVersion, _readsPending;
        string? _readError;

        public OrganizePreviewDialog()
        {
            InitializeComponent();
            InputGuard = PromptInputGuard;
            // Mac ohne F-Tasten: ⌘R ändert (wie Umbenennen in der Mac-Vorlage), ⌘A wählt
            if (KeyDisplay.Mac)
                HelpText.Text = L.T("↑/↓: Zeile · Leertaste: ab- oder anwählen · ⌘A: alle ohne Konflikt wählen · ⌘R: Zielordner bzw. Namen ändern (Eingabe übernimmt, Esc verwirft) · Eingabe: ausführen · Esc: abbrechen");
            FolderLabel.Target = FolderInput;
            NameLabel.Target = NameInput;
            List.Focusable = true;
            List.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
            List.RowDoubleClicked += _ => BeginEdit();
            EditPanel.AddHandler(KeyDownEvent, OnEditKeyDown, RoutingStrategies.Tunnel);
            ExecuteBtn.Click += (_, _) => TryRun();
            CancelBtn.Click += (_, _) => Cancel();
            _ = Result.ContinueWith(_ => _closed.Cancel(), TaskScheduler.Default);   // Lesen im Hintergrund endet mit dem Dialog
        }

        /// <param name="p">Der geprüfte Vorschlag (die Zeilen werden hier geändert und am Ende geliefert).</param>
        /// <param name="allowRename">Durfte die KI umbenennen? Sonst gibt es kein Feld „Neuer Name“.</param>
        /// <param name="fs">Für die Namensprüfung (reiner Text) und den Vergleich von Namen.</param>
        /// <param name="existing">Was im Ordner schon liegt, gelesen für die Zielordner des Vorschlags.</param>
        /// <param name="reread">Liest im Hintergrund neu (für alle genannten Ordner), wenn von Hand ein neuer Ordner eingegeben wurde; null =
        /// nie (der Auftrag prüft vor jeder Datei ohnehin neu).</param>
        public OrganizePreviewDialog(OrganizeProposal p, bool allowRename, IFileSystem fs, ExistingNames existing,
            Func<IReadOnlyList<string>, CancellationToken, Task<ExistingNames>>? reread = null) : this()
        {
            ArgumentNullException.ThrowIfNull(p);
            _rows.AddRange(p.Rows);
            _allowRename = allowRename;
            _fs = fs ?? throw new ArgumentNullException(nameof(fs));
            _existing = existing ?? throw new ArgumentNullException(nameof(existing));
            _reread = reread;
            foreach (OrganizeRow r in _rows) NoteRead(r.Folder);
            NameLabel.IsVisible = NameInput.IsVisible = allowRename;
            string explanation = DisplayText.Visible(p.Explanation);
            ExplanationBlock.Text = L.F("Erklärung der KI: {0}", explanation);
            ExplanationBlock.IsVisible = explanation.Length > 0;
            UnknownBlock.Text = L.F("Die KI nannte {0} unbekannte Dateien – nicht übernommen.", p.UnknownFiles);
            UnknownBlock.IsVisible = p.UnknownFiles > 0;
            Rebuild();
        }

        // ---- für Tests ----

        internal IReadOnlyList<OrganizeRow> Rows => _rows;
        internal string Header => HeaderBlock.Text ?? "";
        internal bool CanRun => _readsPending == 0 && _rows.Any(r => r.Selected && r.State == OrganizeState.Ok) && !_rows.Any(Blocks);
        internal IReadOnlyList<string> GroupTitles => _groupTitles;
        internal IReadOnlyList<OrganizeRow> ListedRows => _listed.OfType<OrganizeRow>().ToList();
        internal OrganizeRow? CurrentRow => List.SelectedIndex >= 0 && List.SelectedIndex < _listed.Count ? _listed[List.SelectedIndex] : null;
        internal string[] Cells(OrganizeRow r) => _cells[r].Select(c => c.Text ?? "").ToArray();
        internal bool IsMuted(OrganizeRow r) => _cells[r][1].Classes.Contains(MutedClass);
        internal bool IsRed(OrganizeRow r) => _cells[r][4].Classes.Contains(ErrorClass);
        internal bool IsSelectable(OrganizeRow r) => r.State != OrganizeState.Unchanged;
        internal string ExplanationText => ExplanationBlock.IsVisible ? ExplanationBlock.Text ?? "" : "";
        internal string UnknownText => UnknownBlock.IsVisible ? UnknownBlock.Text ?? "" : "";
        internal string Status => StatusBlock.Text ?? "";
        internal Button ExecuteButton => ExecuteBtn;
        internal Button CancelButton => CancelBtn;
        internal PickList ListBox => List;
        internal TextBox FolderBox => FolderInput;
        internal TextBox NameBox => NameInput;
        internal bool Editing => _editing != null;
        internal bool Reading => _readsPending > 0;

        protected override bool HasUnsavedChanges => _changed;

        public override void FocusInitial() => List.Focus(NavigationMethod.Tab);

        static bool IsConflict(OrganizeState s) => s is OrganizeState.Invalid or OrganizeState.Duplicate or OrganizeState.Exists;

        /// <summary>Eine gewählte Zeile mit Konflikt sperrt das Ausführen.</summary>
        static bool Blocks(OrganizeRow r) => r.Selected && IsConflict(r.State);

        // ---- Liste ----

        /// <summary>Prüft alle Zeilen neu (nur Speicher) und baut Liste, Kopfzeile und Knopf auf; der Cursor bleibt auf derselben Datei.</summary>
        void Rebuild()
        {
            if (_fs == null) return;
            FolderOrganizer.Check(_rows, _allowRename, _fs, _existing);
            OrganizeRow? current = CurrentRow;
            int oldIndex = List.SelectedIndex;
            StringComparer cmp = _fs.NameComparer;

            _cells.Clear();
            _listed.Clear();
            _groupTitles.Clear();
            var content = new List<(Control, bool)>();
            List<OrganizeRow> moving = _rows.Where(r => r.State != OrganizeState.Unchanged).ToList();
            var groups = moving.GroupBy(r => r.Folder ?? "", cmp)
                .OrderBy(g => g.Key.Length == 0 ? 1 : 0)            // „bleibt im Ordner, umbenannt“ nach den Ordnern
                .ThenBy(g => g.Key, cmp);
            foreach (var g in groups)
            {
                bool isNew = g.Key.Length > 0 && g.Any(r => r.State != OrganizeState.Invalid) && IsNewFolder(g.Key);
                string title = g.Key.Length == 0 ? L.T("Im Ordner (nur umbenannt)")
                    : isNew ? L.F("{0} (neu)", DisplayText.Visible(g.Key)) : DisplayText.Visible(g.Key);
                AddGroup(content, title);
                foreach (OrganizeRow r in g) AddRow(content, r);
            }
            List<OrganizeRow> stay = _rows.Where(r => r.State == OrganizeState.Unchanged).ToList();
            if (stay.Count > 0)
            {
                AddGroup(content, L.T("Bleiben, wie sie sind"));
                foreach (OrganizeRow r in stay) AddRow(content, r);
            }
            int select = current != null && _listed.IndexOf(current) is >= 0 and var i ? i : Math.Max(0, oldIndex);
            List.SetRows(content, select);

            // Kopfzeile: geplant sind die gewählten Zeilen, die etwas ändern
            List<OrganizeRow> planned = moving.Where(r => r.Selected).ToList();
            var folders = planned.Select(r => r.Folder).Where(f => f.Length > 0).Distinct(cmp).ToList();
            int renamed = planned.Count(r => r.NewName.Length > 0 && !string.Equals(r.NewName, r.Item.Name, StringComparison.Ordinal));
            HeaderBlock.Text = L.F("{0} Dateien in {1} Ordner ({2} neu) · {3} umbenannt · {4} bleiben",
                planned.Count, folders.Count, folders.Count(IsNewFolder), renamed, _rows.Count - planned.Count);

            int runnable = _rows.Count(r => r.Selected && r.State == OrganizeState.Ok);
            ExecuteBtn.Content = L.F("_Ausführen ({0})", runnable);
            string? why = _rows.Any(Blocks) ? L.T("Zuerst die rot markierten Zeilen ändern oder abwählen.")
                : _readsPending > 0 ? L.T("Prüfe den Ordner …")
                : runnable == 0 ? L.T("Keine Zeile gewählt.")
                : null;
            ExecuteBtn.IsEnabled = why == null;
            ToolTip.SetTip(ExecuteBtn, why);
            StatusBlock.Text = _readError ?? why ?? "";
            StatusBlock.Classes.Set(ErrorClass, _readError != null || _rows.Any(Blocks));
        }

        bool IsNewFolder(string folder) => !(_existing.Exists(folder, out bool isDir) && isDir);

        void AddGroup(List<(Control, bool)> content, string title)
        {
            var t = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis };
            t.Classes.Add(GroupClass);
            content.Add((t, false));
            _listed.Add(null);
            _groupTitles.Add(title);
        }

        void AddRow(List<(Control, bool)> content, OrganizeRow r)
        {
            bool unchanged = r.State == OrganizeState.Unchanged;
            bool red = Blocks(r);
            bool rename = r.NewName.Length > 0 && !string.Equals(r.NewName, r.Item.Name, StringComparison.Ordinal);
            string state = unchanged ? r.Message ?? L.T("bleibt")
                : IsConflict(r.State) ? r.Message ?? r.State.ToString()
                : !r.Selected ? L.T("abgewählt")
                : r.Folder.Length > 0 && rename ? L.T("wird verschoben und umbenannt")
                : r.Folder.Length > 0 ? L.T("wird verschoben")
                : L.T("wird umbenannt");
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(@"28,*,*,*,220") };
            TextBlock[] cells =
            {
                Cell(unchanged ? @"" : r.Selected ? Checked : Unchecked, 0),
                Cell(DisplayText.Visible(r.Item.Name), 1),
                Cell(DisplayText.Visible(r.Folder), 2),
                Cell(rename ? DisplayText.Visible(r.NewName) : @"", 3),
                Cell(state, 4),
            };
            foreach (TextBlock c in cells)
            {
                c.Classes.Set(MutedClass, unchanged || (!r.Selected && !red));
                grid.Children.Add(c);
            }
            cells[4].Classes.Set(ErrorClass, red);
            if (red) cells[2].Classes.Set(ErrorClass, true);
            ToolTip.SetTip(cells[4], state);
            if (!unchanged)
                cells[0].PointerPressed += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (!IsClosed && AcceptsInput && ReferenceEquals(CurrentRow, r)) Toggle();
                });
            _cells[r] = cells;
            content.Add((grid, true));   // auch unveränderte Zeilen erreicht der Cursor (F2 bzw. Cmd+R ändert sie); anwählen lassen sie sich nicht
            _listed.Add(r);
        }

        static TextBlock Cell(string text, int column)
        {
            var t = new TextBlock
            {
                Text = text,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
            };
            Grid.SetColumn(t, column);
            return t;
        }

        void OnListKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled) return;
            if (e.Key == Key.A && e.KeyModifiers == (KeyDisplay.Mac ? KeyModifiers.Meta : KeyModifiers.Control))
            {
                SelectAllWithoutConflict();
                e.Handled = true;
                return;
            }
            // Cmd+R (Mac, ohne F2; wie Umbenennen in der Mac-Vorlage) öffnet die Felder wie F2 (unter Windows gehört Win+R dem System; kommt sie doch an, ist es dasselbe)
            if (e.Key == Key.R && e.KeyModifiers == KeyModifiers.Meta)
            {
                BeginEdit();
                e.Handled = true;
                return;
            }
            if (e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Down: List.Move(1); break;
                case Key.Up: List.Move(-1); break;
                case Key.PageDown: List.Page(1); break;
                case Key.PageUp: List.Page(-1); break;
                case Key.Home: List.Select(0); break;
                case Key.End: List.Select(List.Count - 1); break;
                case Key.Space: Toggle(); break;
                case Key.F2: BeginEdit(); break;
                case Key.Enter: TryRun(); break;
                default: return;
            }
            e.Handled = true;
        }

        /// <summary>Leertaste: die Zeile unter dem Cursor ab- bzw. wieder anwählen.</summary>
        void Toggle()
        {
            if (CurrentRow is not { State: not OrganizeState.Unchanged } r) return;
            r.Selected = !r.Selected;
            _changed = true;
            Rebuild();
        }

        /// <summary>Strg+A: jede Zeile ohne Konflikt wählen (die anderen bleiben, wie sie sind).</summary>
        void SelectAllWithoutConflict()
        {
            foreach (OrganizeRow r in _rows)
                if (r.State == OrganizeState.Ok && !r.Selected)
                {
                    r.Selected = true;
                    _changed = true;
                }
            Rebuild();
        }

        // ---- Bearbeiten (F2) ----

        /// <summary>F2 bzw. Cmd+R: auch an einer unveränderten Zeile (etwa nach dem Zurücksetzen auf den Ausgangszustand) – wählbar wird sie erst, wenn sie etwas ändert.</summary>
        void BeginEdit()
        {
            if (CurrentRow is not { } r) return;
            _editing = r;
            // vorbelegt wie gezeigt (ohne unsichtbare Zeichen); unverändert übernommen bleibt der Wert, wie er war
            _folderPrefill = DisplayText.Visible(r.Folder);
            _namePrefill = DisplayText.Visible(r.NewName.Length > 0 ? r.NewName : r.Item.Name);
            FolderInput.Text = _folderPrefill;
            NameInput.Text = _namePrefill;
            EditPanel.IsVisible = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (_editing == null) return;
                FolderInput.Focus(NavigationMethod.Tab);
                FolderInput.SelectAll();
            }, DispatcherPriority.Input);
        }

        void OnEditKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled || e.KeyModifiers != KeyModifiers.None || _editing == null) return;
            if (e.Key == Key.Enter) CommitEdit();
            else if (e.Key == Key.Escape) EndEdit();
            else return;
            e.Handled = true;
        }

        void CommitEdit()
        {
            if (_editing is not { } r || _fs == null) return;
            string folder = FolderInput.Text ?? "";
            if (!string.Equals(folder, _folderPrefill, StringComparison.Ordinal))
            {
                r.Folder = folder;
                _changed = true;
            }
            string name = (NameInput.Text ?? "").Trim();
            if (_allowRename && !string.Equals(name, _namePrefill, StringComparison.Ordinal))
            {
                r.NewName = name.Length == 0 || string.Equals(name, r.Item.Name, StringComparison.Ordinal) ? "" : name;
                _changed = true;
            }
            EndEdit();
            if (NoteRead(r.Folder)) _ = ReadAgainAsync();
            Rebuild();
        }

        void EndEdit()
        {
            _editing = null;
            EditPanel.IsVisible = false;
            List.Focus(NavigationMethod.Tab);
        }

        /// <summary>Merkt einen gültigen Ordner zum Lesen vor; true = er war noch nicht gelesen.</summary>
        bool NoteRead(string folder)
        {
            if (_fs == null) return false;
            string? f = FolderOrganizer.NormalizeFolder(folder, _fs, out _);
            if (string.IsNullOrEmpty(f) || _read.Contains(f, _fs.NameComparer)) return false;
            _read.Add(f);
            return true;
        }

        /// <summary>Liest im Hintergrund neu, was im Ordner liegt (alle genannten Ordner); solange ist „Ausführen“ gesperrt.</summary>
        async Task ReadAgainAsync()
        {
            if (_reread == null) return;
            int version = ++_readVersion;
            _readsPending++;
            try
            {
                ExistingNames e = await _reread(_read.ToList(), _closed.Token);
                if (version == _readVersion && !IsClosed)
                {
                    _existing = e;
                    _readError = null;
                }
            }
            catch (OperationCanceledException)
            {
                // Dialog geschlossen
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // der Ordner ist nicht lesbar: bekannt bleibt, was schon gelesen war; der Auftrag prüft vor jeder Datei ohnehin neu
                Trace.TraceWarning(@"OrganizePreviewDialog: " + e.GetType().Name);
                if (version == _readVersion) _readError = L.T("Der Ordner ließ sich nicht neu lesen – geprüft wird beim Ausführen.");
            }
            finally
            {
                _readsPending--;
                if (!IsClosed) Rebuild();
            }
        }

        // ---- Ausführen ----

        void TryRun()
        {
            if (!AcceptsInput || IsClosed) return;
            if (_editing != null)
            {
                CommitEdit();   // erst übernehmen und das Ergebnis zeigen, nicht im selben Tastendruck ausführen
                return;
            }
            Rebuild();
            if (!CanRun) return;
            Close(_rows.ToList());
        }
    }
}
