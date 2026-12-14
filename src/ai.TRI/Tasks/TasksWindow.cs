using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace Aitri.Tasks
{
    /// <summary>Was das Aufgabenfenster braucht (implementiert von der Oberfläche, <see cref="UiHost"/>).</summary>
    public interface ITasksWindowHost
    {
        /// <summary>Die Belegdaten mit den Aufgaben; null = hier nicht möglich (kein Einstellungsort zum Schreiben).</summary>
        DocStore? Docs { get; }

        /// <summary>Betrachterregeln (Beleg ansehen).</summary>
        AppServices Services { get; }

        /// <summary>Shell (Programme starten).</summary>
        IPlatform Platform { get; }

        /// <summary>
        /// Die eigenen Übersichten (Ordner „Übersichten“ im Einstellungsort, Stand 5); null = hier nicht möglich (kein Einstellungsort zum
        /// Schreiben). Immer derselbe Speicher (er merkt sich, was er gelesen hat – für „inzwischen geändert“); angelegt erst bei Bedarf.
        /// </summary>
        OverviewStore? Overviews { get; }
    }

    /// <summary>
    /// Aufgaben und Fristen (Konzept „Daten aus Belegen“, Stufe B): eine Liste nach Fälligkeit mit Filtern (offen, fällig und überfällig,
    /// überfällig, erledigt, alle; je Mandant), rechts die Einzelheiten (Grundlage mit Fundstelle und „ohne Gewähr“, Beleg, Verlauf), unten
    /// Erledigt / Wartet / Wieder öffnen / Beleg ansehen (F3), eine Notiz, eine neue Aufgabe von Hand, die Fälligkeit ändern und der
    /// iCal-Export. Keine Zuweisung an Personen, keine Boards. Datenbankzugriffe im Hintergrund; F5 liest neu, Esc schließt.
    /// </summary>
    public sealed class TasksWindow : Window
    {
        readonly ITasksWindowHost _host;
        readonly ComboBox _filterBox = new() { MinWidth = 200 };
        readonly ComboBox _clientBox = new() { MinWidth = 160 };
        readonly TextBlock _countText = new() { VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } };
        readonly ListBox _list = new();
        readonly SelectableTextBlock _details = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(10, 0, 0, 0) };
        readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinHeight = 18 };
        readonly TextBox _noteBox = new() { PlaceholderText = L.T("Notiz zur gewählten Aufgabe") };
        readonly TextBox _titleBox = new() { PlaceholderText = L.T("Titel einer neuen Aufgabe") };
        readonly TextBox _dateBox = new() { PlaceholderText = L.T("Fällig am (TT.MM.JJJJ)"), Width = 170 };
        readonly Button _doneButton = new() { Content = L.T("_Erledigt") };
        readonly Button _waitButton = new() { Content = L.T("_Wartet") };
        readonly Button _reopenButton = new() { Content = L.T("Wieder ö_ffnen") };
        readonly Button _viewButton = new() { Content = L.T("Beleg an_sehen (F3)") };
        readonly Button _noteButton = new() { Content = L.T("_Notiz hinzufügen") };
        readonly Button _addButton = new() { Content = L.T("Neue _Aufgabe") };
        readonly Button _dueButton = new() { Content = L.T("_Fälligkeit setzen") };
        readonly Button _icsButton = new() { Content = L.T("_iCal exportieren …") };
        List<TaskItem> _all = new();
        List<TaskItem> _shown = new();
        bool _updating;
        int _busy;

        public TasksWindow(ITasksWindowHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            Title = L.T("Aufgaben und Fristen");
            Width = 1100;
            Height = 640;
            MinWidth = 640;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is Avalonia.Media.IBrush b) Background = b;

            foreach ((TaskFilter _, string name) in TaskList.Filters) _filterBox.Items.Add(name);
            _filterBox.SelectedIndex = 0;
            AutomationProperties.SetName(_filterBox, L.T("Filter der Aufgaben"));
            AutomationProperties.SetName(_clientBox, L.T("Mandant"));
            AutomationProperties.SetName(_list, L.T("Aufgabenliste"));
            AutomationProperties.SetName(_dateBox, L.T("Fälligkeit"));
            _filterBox.SelectionChanged += (_, _) => { if (!_updating) Show(); };
            _clientBox.SelectionChanged += (_, _) => { if (!_updating) Show(); };
            _list.SelectionChanged += (_, _) => ShowCurrent();

            _doneButton.Click += (_, _) => Run(() => SetStateAsync(TaskState.Done));
            _waitButton.Click += (_, _) => Run(() => SetStateAsync(TaskState.Waiting));
            _reopenButton.Click += (_, _) => Run(() => SetStateAsync(TaskState.Open));
            _viewButton.Click += (_, _) => Run(ViewAsync);
            _noteButton.Click += (_, _) => Run(AddNoteAsync);
            _addButton.Click += (_, _) => Run(AddTaskAsync);
            _dueButton.Click += (_, _) => Run(SetDueAsync);
            _icsButton.Click += (_, _) => Run(ExportAsync);

            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(new Label { Content = L.T("_Zeigen"), Target = _filterBox, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(_filterBox);
            head.Children.Add(new Label { Content = L.T("_Mandant"), Target = _clientBox, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(_clientBox);
            head.Children.Add(_countText);
            var headGrid = new Grid { ColumnDefinitions = new ColumnDefinitions(@"*,Auto") };
            headGrid.Children.Add(head);
            Grid.SetColumn(_icsButton, 1);
            headGrid.Children.Add(_icsButton);
            DockPanel.SetDock(headGrid, Dock.Top);

            var hint = new TextBlock
            {
                Text = L.T("Fristen leiten Regeln aus den Belegdaten ab – ohne Gewähr. Unsichere Fristen sind markiert; Fristen im Beleg prüfen. F3: Beleg ansehen · F5: neu lesen · Esc: schließen"),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), Classes = { "muted" },
            };
            DockPanel.SetDock(hint, Dock.Bottom);
            DockPanel.SetDock(_status, Dock.Bottom);
            _status.Margin = new Thickness(0, 6, 0, 0);

            var stateRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
            stateRow.Children.Add(_doneButton);
            stateRow.Children.Add(_waitButton);
            stateRow.Children.Add(_reopenButton);
            stateRow.Children.Add(_viewButton);
            DockPanel.SetDock(stateRow, Dock.Bottom);

            var noteRow = new Grid { ColumnDefinitions = new ColumnDefinitions(@"*,Auto"), ColumnSpacing = 8, Margin = new Thickness(0, 6, 0, 0) };
            noteRow.Children.Add(_noteBox);
            Grid.SetColumn(_noteButton, 1);
            noteRow.Children.Add(_noteButton);
            DockPanel.SetDock(noteRow, Dock.Bottom);

            var newRow = new Grid { ColumnDefinitions = new ColumnDefinitions(@"*,Auto,Auto,Auto"), ColumnSpacing = 8, Margin = new Thickness(0, 6, 0, 0) };
            newRow.Children.Add(_titleBox);
            Grid.SetColumn(_dateBox, 1);
            newRow.Children.Add(_dateBox);
            Grid.SetColumn(_addButton, 2);
            newRow.Children.Add(_addButton);
            Grid.SetColumn(_dueButton, 3);
            newRow.Children.Add(_dueButton);
            DockPanel.SetDock(newRow, Dock.Bottom);

            var middle = new Grid { ColumnDefinitions = new ColumnDefinitions(@"3*,2*") };
            middle.Children.Add(_list);
            var scroll = new ScrollViewer { Content = _details };
            Grid.SetColumn(scroll, 1);
            middle.Children.Add(scroll);

            var root = new DockPanel { Margin = new Thickness(10) };
            root.Children.Add(headGrid);
            root.Children.Add(hint);
            root.Children.Add(_status);
            root.Children.Add(stateRow);
            root.Children.Add(noteRow);
            root.Children.Add(newRow);
            root.Children.Add(middle);
            Content = root;

            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            Opened += (_, _) => _list.Focus(NavigationMethod.Tab);
            UpdateButtons();
            _ = ReloadAsync(null);
        }

        // ---- für Tests ----

        internal IReadOnlyList<TaskItem> Shown => _shown;
        internal TaskItem? Current => _list.SelectedIndex is int i && i >= 0 && i < _shown.Count ? _shown[i] : null;
        internal bool Idle => _busy == 0 && Ready;
        internal bool Ready { get; private set; }
        internal string Status => _status.Text ?? "";
        internal string DetailsText => _details.Text ?? "";
        internal Button DoneButton => _doneButton;
        internal Button NoteButton => _noteButton;
        internal Button AddButton => _addButton;
        internal TextBox NoteBox => _noteBox;
        internal TextBox TitleBox => _titleBox;
        internal TextBox DateBox => _dateBox;
        internal ListBox List => _list;
        internal void SetFilter(TaskFilter f) => _filterBox.SelectedIndex = TaskList.Filters.Select(x => x.Filter).ToList().IndexOf(f);

        static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.Key == Key.F3)
            {
                e.Handled = true;
                Run(ViewAsync);
            }
            else if (e.Key == Key.F5)
            {
                e.Handled = true;
                Run(() => ReloadAsync(Current?.Id));
            }
        }

        /// <summary>Führt eine Aktion aus und zeigt jede Ausnahme als Meldung (nie ein Absturz des Fensters).</summary>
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

        async Task ReloadAsync(long? select)
        {
            if (_host.Docs is not { } docs)
            {
                ShowStatus(L.T("Aufgaben gibt es hier nicht (kein Einstellungsort zum Schreiben)."), error: true);
                Ready = true;
                return;
            }
            _busy++;
            try
            {
                _all = (await Task.Run(() => docs.Tasks())).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowStatus(L.F("Die Aufgaben ließen sich nicht lesen: {0}", e.Message), error: true);
            }
            finally
            {
                _busy--;
            }
            _updating = true;
            string? client = _clientBox.SelectedIndex > 0 ? _clientBox.SelectedItem as string : null;
            _clientBox.Items.Clear();
            _clientBox.Items.Add(L.T("Alle Mandanten"));
            foreach (string c in TaskList.Clients(_all)) _clientBox.Items.Add(c);
            int at = client == null ? 0 : _clientBox.Items.IndexOf(client);
            _clientBox.SelectedIndex = at < 0 ? 0 : at;
            _updating = false;
            Show(select);
            Ready = true;
        }

        void Show(long? select = null)
        {
            long? keep = select ?? Current?.Id;
            TaskFilter filter = TaskList.Filters[Math.Max(0, _filterBox.SelectedIndex)].Filter;
            string? client = _clientBox.SelectedIndex > 0 ? _clientBox.SelectedItem as string : null;
            DateOnly today = Today;
            _shown = TaskList.Apply(_all, filter, client, today).ToList();
            _list.ItemsSource = _shown.Select(t => TaskList.Line(t, today)).ToList();
            int i = keep is { } id ? _shown.FindIndex(t => t.Id == id) : -1;
            _list.SelectedIndex = i >= 0 ? i : _shown.Count > 0 ? 0 : -1;
            TaskSummary sum = new(_all.Count(t => t.Overdue(today)), _all.Count(t => t.DueSoon(today)));
            int open = _all.Count(t => t.State != TaskState.Done);
            _countText.Text = (open == 1 ? L.T("1 offene Aufgabe") : L.F("{0} offene Aufgaben", open)) + (sum.Total > 0 ? " · " + sum.Text() : "");
            ShowCurrent();
        }

        void ShowCurrent()
        {
            _details.Text = Current is { } t ? TaskList.Details(t)
                : _all.Count == 0 ? L.T("Noch keine Aufgaben. Aufgaben entstehen beim Ablegen von Belegen mit Belegdaten (Zahlungen, Fristen, Kündigungen) oder hier von Hand.")
                : L.T("Keine Aufgabe in dieser Ansicht.");
            UpdateButtons();
        }

        void UpdateButtons()
        {
            TaskItem? t = Current;
            _doneButton.IsEnabled = t is { State: not TaskState.Done };
            _waitButton.IsEnabled = t is { State: TaskState.Open };
            _reopenButton.IsEnabled = t is { State: not TaskState.Open };
            _viewButton.IsEnabled = t?.DocPath != null;
            _noteButton.IsEnabled = t != null;
            _dueButton.IsEnabled = t is { State: not TaskState.Done };
        }

        void ShowStatus(string text, bool error)
        {
            _status.Text = text;
            _status.Classes.Set("error", error);
        }

        async Task SetStateAsync(TaskState state)
        {
            if (Current is not { } t || _host.Docs is not { } docs) return;
            string note = _noteBox.Text ?? "";
            await Task.Run(() => docs.SetState(t.Id, state, note));
            _noteBox.Text = "";
            ShowStatus(L.F("„{0}“: {1}.", t.Title, DocStore.StateName(state)), error: false);
            await ReloadAsync(t.Id);
        }

        async Task AddNoteAsync()
        {
            if (Current is not { } t || _host.Docs is not { } docs) return;
            string text = (_noteBox.Text ?? "").Trim();
            if (text.Length == 0)
            {
                ShowStatus(L.T("Erst die Notiz eingeben."), error: true);
                _noteBox.Focus();
                return;
            }
            await Task.Run(() => docs.AddNote(t.Id, text));
            _noteBox.Text = "";
            ShowStatus(L.T("Notiz gespeichert."), error: false);
            await ReloadAsync(t.Id);
        }

        async Task AddTaskAsync()
        {
            if (_host.Docs is not { } docs) return;
            string title = (_titleBox.Text ?? "").Trim();
            if (title.Length == 0)
            {
                ShowStatus(L.T("Erst den Titel der Aufgabe eingeben."), error: true);
                _titleBox.Focus();
                return;
            }
            if (!TaskList.TryParseDate(_dateBox.Text, Today, out DateOnly? due))
            {
                ShowStatus(L.T("Das Datum ist nicht lesbar (TT.MM.JJJJ)."), error: true);
                _dateBox.Focus();
                return;
            }
            string client = _clientBox.SelectedIndex > 0 && _clientBox.SelectedItem is string c ? c : DocTypes.DefaultClient;
            long id = await Task.Run(() => docs.AddTask(title, due, client));
            _titleBox.Text = _dateBox.Text = "";
            ShowStatus(L.F("Aufgabe „{0}“ angelegt.", title), error: false);
            await ReloadAsync(id);
        }

        async Task SetDueAsync()
        {
            if (Current is not { } t || _host.Docs is not { } docs) return;
            if (!TaskList.TryParseDate(_dateBox.Text, Today, out DateOnly? due))
            {
                ShowStatus(L.T("Das Datum ist nicht lesbar (TT.MM.JJJJ)."), error: true);
                _dateBox.Focus();
                return;
            }
            await Task.Run(() => docs.SetDue(t.Id, due));
            _dateBox.Text = "";
            ShowStatus(L.F("Fälligkeit von „{0}“ geändert.", t.Title), error: false);
            await ReloadAsync(t.Id);
        }

        /// <summary>F3: der Beleg im eingestellten Betrachter (Betrachterregel), sonst mit dem Standardprogramm.</summary>
        async Task ViewAsync()
        {
            if (Current?.DocPath is not { } path) return;
            IShell shell = _host.Platform.Shell;
            ToolRule? rule = _host.Services.Settings.Tools.ViewerFor(FsPath.Name(path));
            string dir = FsPath.Parent(path) ?? path;
            try
            {
                if (rule != null) await Task.Run(() => shell.OpenWith(rule.Program, rule.Arguments, path, dir));
                else await Task.Run(() => shell.OpenWithDefault(path));
            }
            catch (Exception e)
            {
                // bewusst jede Ausnahme: ein Programm, das nicht startet, darf das Fenster nicht mitreißen
                ShowStatus(L.F("{0} lässt sich nicht ansehen: {1}", FsPath.Name(path), e.Message), error: true);
            }
        }

        /// <summary>Die offenen Aufgaben mit Datum als .ics (Datei wählen, im Hintergrund schreiben).</summary>
        async Task ExportAsync()
        {
            List<TaskItem> tasks = _all.Where(t => t.State != TaskState.Done && t.Due != null).ToList();
            if (tasks.Count == 0)
            {
                ShowStatus(L.T("Keine offene Aufgabe mit Datum zum Exportieren."), error: false);
                return;
            }
            var ics = new FilePickerFileType(L.T("Kalender (iCal)")) { Patterns = ["*.ics"], MimeTypes = ["text/calendar"] };
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = L.T("Aufgaben als Kalender exportieren"),
                SuggestedFileName = TaskList.IcsFileName,
                DefaultExtension = "ics",
                FileTypeChoices = [ics],
                ShowOverwritePrompt = true,
            });
            if (file == null) return;
            string? path;
            using (file) path = file.TryGetLocalPath();
            if (path == null)
            {
                ShowStatus(L.T("Nur Dateien mit einem lokalen Pfad lassen sich verwenden."), error: true);
                return;
            }
            string text = TaskCalendar.Ics(tasks, DateTime.UtcNow);
            try
            {
                await Task.Run(() => File.WriteAllText(path, text, new UTF8Encoding(false)));
                ShowStatus(tasks.Count == 1 ? L.F("1 Termin exportiert: {0}", path) : L.F("{0} Termine exportiert: {1}", tasks.Count, path), error: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowStatus(L.F("Der Kalender ließ sich nicht schreiben: {0}", e.Message), error: true);
            }
        }
    }
}
