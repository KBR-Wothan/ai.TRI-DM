using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Das Ergebnis einer Prüfung (Konzept 5.3): Titel, Zähler je Zustand, die Liste (abweichend, fehlt und nicht lesbar oben, dann in
    /// Ordnung; je Zeile Zustand, Pfad und ggf. Einzelheit), ein Filter nach Zustand (Auswahlfeld, ↑/↓) und der Export als Text (Strg+S oder
    /// „Als Text speichern“, Dateidialog). Die Daten kommen vom fertigen Auftrag – das Fenster liest keine Dateien; der Export schreibt im
    /// Hintergrund. Ganz per Tastatur; Enter und Esc schließen.
    /// </summary>
    public partial class ChecksumResultWindow : Overlay
    {
        readonly ChecksumVerifyJob? _job;
        readonly IFileSystem? _fs;
        IReadOnlyList<ChecksumResult> _all = [];
        readonly List<ChecksumResult> _shown = new();
        Task _exporting = Task.CompletedTask;

        public ChecksumResultWindow()
        {
            InitializeComponent();
            PickPath = PickWithDialogAsync;
            CloseButton.Click += (_, _) => Close(true);
            SaveButton.Click += (_, _) => _ = ExportAsync();
            FilterBox.SelectionChanged += (_, _) => Refill();
            // Enter in der Liste schließt (das Auswahlfeld und die Knöpfe behalten ihr eigenes Enter)
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || e.Source is not (ListBox or ListBoxItem)) return;
                Close(true);
                e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.S || e.KeyModifiers != KeyModifiers.Control) return;
                _ = ExportAsync();
                e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }

        /// <param name="fs">Zum Schreiben des Exports – nur im Hintergrund benutzt.</param>
        public ChecksumResultWindow(ChecksumVerifyJob job, IFileSystem fs) : this()
        {
            _job = job ?? throw new ArgumentNullException(nameof(job));
            _fs = fs ?? throw new ArgumentNullException(nameof(fs));
            _all = ChecksumVerifyJob.ProblemsFirst(job.Results);
            HeadingText.Text = job.Title;
            AutomationProperties.SetName(this, job.Title);
            CountsBlock.Text = ChecksumVerifyJob.CountsText(_all.ToList());
            FilterBox.ItemsSource = new[]
            {
                L.T("Alle"), ChecksumVerifyJob.StateText(ChecksumState.Mismatch), ChecksumVerifyJob.StateText(ChecksumState.Missing),
                ChecksumVerifyJob.StateText(ChecksumState.Unreadable), ChecksumVerifyJob.StateText(ChecksumState.Ok),
            };
            FilterBox.SelectedIndex = 0;
            Refill();
        }

        // für Tests
        internal string CountsText => CountsBlock.Text ?? "";
        internal string StatusLine => StatusText.Text ?? "";
        internal ComboBox Filter => FilterBox;
        internal IReadOnlyList<string> ShownLines => ResultList.Items.OfType<string>().ToList();
        internal ListBox List => ResultList;

        /// <summary>Fragt den Pfad der Textdatei (Dateidialog); Vorschlag ist der Dateiname. Null = abgebrochen. Tests ersetzen es.</summary>
        internal Func<string, Task<string?>> PickPath { get; set; }

        /// <summary>Der laufende bzw. letzte Export (für Tests).</summary>
        internal Task Exporting => _exporting;

        bool _focusRetried;

        /// <summary>
        /// Der Fokus in die Liste (↑/↓ blättern); lässt sie ihn noch nicht an (Zeilen noch nicht angelegt), vorerst auf „Schließen“ und nach
        /// dem nächsten Layout noch einmal in die Liste (einmal, und nur, wenn der Fokus noch auf „Schließen“ steht) – sonst schlösse Eingabe
        /// das Fenster, und ↑/↓ täten nichts.
        /// </summary>
        public override void FocusInitial()
        {
            if (FocusList()) return;
            CloseButton.Focus(NavigationMethod.Tab);
            if (ResultList.ItemCount == 0 || _focusRetried) return;
            _focusRetried = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsClosed && CloseButton.IsFocused) FocusList();
            }, DispatcherPriority.Loaded);
        }

        /// <summary>Den Fokus auf die gewählte Zeile (wie in den anderen Listen des Programms); gibt es sie noch nicht, auf die Liste.</summary>
        bool FocusList()
        {
            if (ResultList.ItemCount == 0) return false;
            if (ResultList.ContainerFromIndex(Math.Max(0, ResultList.SelectedIndex)) is Control row) row.Focus(NavigationMethod.Tab);
            else ResultList.Focus(NavigationMethod.Tab);
            return ResultList.IsKeyboardFocusWithin;
        }

        void Refill()
        {
            ChecksumState? only = FilterBox.SelectedIndex switch
            {
                1 => ChecksumState.Mismatch,
                2 => ChecksumState.Missing,
                3 => ChecksumState.Unreadable,
                4 => ChecksumState.Ok,
                _ => null,
            };
            _shown.Clear();
            _shown.AddRange(_all.Where(r => only == null || r.State == only));
            ResultList.ItemsSource = _shown.Select(Line).ToList();
            if (_shown.Count > 0) ResultList.SelectedIndex = 0;
        }

        static string Line(ChecksumResult r)
            => ChecksumVerifyJob.StateText(r.State) + "   " + r.Path + (string.IsNullOrEmpty(r.Detail) ? "" : "   – " + r.Detail);

        /// <summary>Strg+S: Dateidialog, dann schreibt der Hintergrund den Text; das Ergebnis steht in der Zeile unter der Liste.</summary>
        Task ExportAsync() => _exporting = ExportCoreAsync();

        async Task ExportCoreAsync()
        {
            if (_job == null || _fs == null) return;
            string? path = await PickPath(FsPath.Name(_job.ChecksumFile) + @".txt");
            if (string.IsNullOrEmpty(path)) return;
            string text = _job.ToText();
            IFileSystem fs = _fs;
            try
            {
                await Task.Run(() =>
                {
                    using Stream s = fs.Create(path, overwrite: true);
                    byte[] bytes = new UTF8Encoding(false).GetBytes(text);
                    s.Write(bytes, 0, bytes.Length);
                }).ConfigureAwait(true);
                StatusText.Text = L.F("Gespeichert: {0}", path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = L.F("Nicht gespeichert: {0}", e.Message);
            }
        }

        /// <summary>Der Dateidialog des Systems (Speichern unter, mit Rückfrage beim Überschreiben).</summary>
        async Task<string?> PickWithDialogAsync(string suggested)
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
            var text = new FilePickerFileType(L.T("Textdatei")) { Patterns = [@"*.txt"], MimeTypes = [@"text/plain"] };
            IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = L.T("Ergebnis als Text speichern"), SuggestedFileName = suggested, DefaultExtension = @"txt", FileTypeChoices = [text], ShowOverwritePrompt = true,
            });
            if (file == null) return null;
            using (file)
            {
                string? local = file.TryGetLocalPath();
                if (local == null) StatusText.Text = L.T("Nur Dateien mit einem lokalen Pfad lassen sich verwenden.");
                return local;
            }
        }
    }
}
