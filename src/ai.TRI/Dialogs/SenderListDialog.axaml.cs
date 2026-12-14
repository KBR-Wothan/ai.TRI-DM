using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Absenderliste bearbeiten (aus „Namen aus dem Inhalt“ im Mehrfach-Umbenennen; gezeigt in einem eigenen Fenster, damit der Dialog dahinter
    /// bleibt): Liste Langform → Kurzform, Felder für einen Eintrag, Hinzufügen (auch Eingabe in einem Feld; gleiche Langform ersetzt den
    /// Eintrag), Ändern (gewählte Zeile – eine Langform, die schon da ist, führt beide zusammen), Löschen (auch Entf in der Liste),
    /// Zusammenführen (alle Einträge mit der Kurzform der gewählten Zeile bekommen die Kurzform aus dem Feld), Importieren und Exportieren als
    /// Textdatei „Langform=Kurzform“ (gelesen und geschrieben im Hintergrund; ein Import ergänzt die Liste und nennt übergangene Zeilen) und –
    /// aus dem Job-Fenster des Belegeingangs – „Aus dem Archiv …“ (Absendergruppen des Archivbestands; ergänzt nur neue Absender). Ergebnis:
    /// die bearbeitete Liste (OK, Eingabe außerhalb der Felder), null bei Esc/Abbrechen. Ganz per Tastatur.
    /// </summary>
    public partial class SenderListDialog : Overlay
    {
        /// <summary>Größere Dateien werden nicht importiert.</summary>
        const int MaxImportBytes = 1 << 20;

        const int MaxProblemsShown = 5;

        SenderList _list = new();
        bool _busy;
        Func<Task<IReadOnlyList<SenderGroup>?>>? _archive;

        public SenderListDialog()
        {
            InitializeComponent();
            EntryList.SelectionChanged += (_, _) => FillFromSelection();
            AddButton.Click += (_, _) => Add();
            ChangeButton.Click += (_, _) => Change();
            RemoveButton.Click += (_, _) => Remove();
            MergeButton.Click += (_, _) => Merge();
            ImportButton.Click += (_, _) => _ = ImportAsync();
            ExportButton.Click += (_, _) => _ = ExportAsync();
            ArchiveButton.Click += (_, _) => _ = FromArchiveAsync();
            OkButton.Click += (_, _) => Close(_list.Clone());
            CloseButton.Click += (_, _) => Cancel();
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            PickFile = PickWithSystemAsync;
        }

        /// <param name="list">Die Liste; bearbeitet wird eine Kopie.</param>
        public SenderListDialog(SenderList list) : this()
        {
            _list = list.Clone();
            _initial = Lines;
            Refresh(-1);
        }

        /// <param name="list">Die Liste; bearbeitet wird eine Kopie.</param>
        /// <param name="archive">
        /// Absendergruppen aus dem Archivbestand des Jobs (<see cref="SenderSeeding.Groups"/>, liest im Hintergrund; null = noch kein Bestand
        /// eingelesen) – mit ihr gibt es „Aus dem Archiv …“ (<see cref="Inbox.SenderSeedDialog"/>), das neue Absender ergänzt.
        /// </param>
        public SenderListDialog(SenderList list, Func<Task<IReadOnlyList<SenderGroup>?>> archive) : this(list)
        {
            _archive = archive;
            ArchiveButton.IsVisible = true;
        }

        string[] _initial = Array.Empty<string>();   // Stand beim Öffnen: Vergleich für ungespeicherte Änderungen (Zurückändern zählt nicht)

        protected override bool HasUnsavedChanges => !Lines.SequenceEqual(_initial);

        /// <summary>Das Fenster hat keine Meldungszeile: der Hinweis steht in der Hinweiszeile des Dialogs.</summary>
        protected override void ShowUnsavedHint(string text) => ShowHint(text, error: false);

        // für Tests
        internal string[] Lines => _list.Entries.Select(Line).ToArray();
        internal string? HintText => HintBlock.Text;

        /// <summary>Dateidialog (<c>true</c>: speichern, sonst öffnen); liefert den lokalen Pfad oder null. Für Tests ersetzbar.</summary>
        internal Func<bool, Task<string?>> PickFile { get; set; }

        public override void FocusInitial() => LongInput.Focus(NavigationMethod.Tab);

        static string Line((string Long, string Short) e) => e.Long + @" → " + e.Short;

        void Refresh(int select)
        {
            EntryList.ItemsSource = _list.Entries.Select(Line).ToArray();
            EntryList.SelectedIndex = select < 0 || _list.Entries.Count == 0 ? -1 : Math.Min(select, _list.Entries.Count - 1);
        }

        void ShowHint(string text, bool error)
        {
            HintBlock.Text = text;
            HintBlock.Classes.Set(RenameRowView.ErrorClass, error);
        }

        /// <summary>Eine gewählte Zeile kommt in die Felder (zum Ändern).</summary>
        void FillFromSelection()
        {
            int i = EntryList.SelectedIndex;
            if (i < 0 || i >= _list.Entries.Count) return;
            LongInput.Text = _list.Entries[i].Long;
            ShortInput.Text = _list.Entries[i].Short;
        }

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter && (ReferenceEquals(e.Source, LongInput) || ReferenceEquals(e.Source, ShortInput)))
            {
                Add();
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && EntryList.IsKeyboardFocusWithin && e.Source is not TextBox)
            {
                Remove();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && e.Source is not Button)   // Knöpfe behandeln Enter selbst; sonst (Liste) wie OK
            {
                Close(_list.Clone());
                e.Handled = true;
            }
        }

        /// <summary>Fügt den Eintrag aus den Feldern hinzu (gleiche Langform: ersetzt); danach sind die Felder leer für den nächsten.</summary>
        void Add()
        {
            string longForm = LongInput.Text ?? "", shortForm = ShortInput.Text ?? "";
            try
            {
                _list.Add(longForm, shortForm);
            }
            catch (ArgumentException e)
            {
                ShowHint(e.Message, error: true);
                return;
            }
            Refresh(-1);
            LongInput.Text = ShortInput.Text = "";
            LongInput.Focus(NavigationMethod.Tab);
            ShowHint(L.F("Übernommen: {0} → {1}", longForm.Trim(), shortForm.Trim()), error: false);
        }

        /// <summary>Ersetzt die gewählte Zeile durch die Felder; nennt die Langform einen anderen Eintrag, werden beide zusammengeführt.</summary>
        void Change()
        {
            int i = EntryList.SelectedIndex;
            if (i < 0 || i >= _list.Entries.Count)
            {
                ShowHint(L.T("Bitte erst einen Eintrag wählen."), error: true);
                return;
            }
            string old = _list.Entries[i].Long, longForm = LongInput.Text ?? "";
            SenderList changed = _list.Clone();
            try
            {
                changed.Add(longForm, ShortInput.Text ?? "");   // gleiche Langform: an derselben Stelle ersetzt
            }
            catch (ArgumentException e)
            {
                ShowHint(e.Message, error: true);
                return;
            }
            // eine andere Langform: die alte Zeile fällt weg (nennt die neue einen vorhandenen Eintrag, sind beide damit zusammengeführt)
            if (!SenderList.Same(old, longForm)) changed.Remove(old);
            _list = changed;
            Refresh(_list.Entries.ToList().FindIndex(x => SenderList.Same(x.Long, longForm)));
            ShowHint(L.T("Eintrag geändert."), error: false);
        }

        /// <summary>Löscht alle markierten Einträge (Strg/Umschalt+Klick markiert mehrere); danach ist die Zeile an der ersten Stelle gewählt.</summary>
        void Remove()
        {
            List<int> marked = EntryList.Selection.SelectedIndexes.Where(x => x >= 0 && x < _list.Entries.Count).Distinct().OrderBy(x => x).ToList();
            if (marked.Count == 0)
            {
                ShowHint(L.T("Bitte erst einen Eintrag wählen."), error: true);
                return;
            }
            List<string> removed = marked.Select(x => _list.Entries[x].Long).ToList();
            foreach (string r in removed) _list.Remove(r);
            Refresh(marked[0]);
            if (_list.Entries.Count > 0) EntryList.ContainerFromIndex(EntryList.SelectedIndex)?.Focus(NavigationMethod.Tab);
            else LongInput.Focus(NavigationMethod.Tab);
            ShowHint(removed.Count == 1 ? L.F("Gelöscht: {0}", removed[0]) : L.F("{0} Einträge gelöscht.", removed.Count), error: false);
        }

        // für Tests: Einträge markieren wie mit Strg+Klick
        internal void Mark(params int[] indexes)
        {
            EntryList.Selection.Clear();
            foreach (int i in indexes) EntryList.Selection.Select(i);
        }

        /// <summary>
        /// Zusammenführen (Konzept 5.6): alle Einträge mit der Kurzform der gewählten Zeile bekommen die Kurzform aus dem Feld
        /// (<see cref="SenderList.RenameShort"/>) – so fallen zwei Schreibweisen eines Absenders unter eine Kurzform.
        /// </summary>
        void Merge()
        {
            int i = EntryList.SelectedIndex;
            if (i < 0 || i >= _list.Entries.Count)
            {
                ShowHint(L.T("Bitte erst einen Eintrag wählen."), error: true);
                return;
            }
            string old = _list.Entries[i].Short, target = (ShortInput.Text ?? "").Trim();
            if (string.Equals(old, target, StringComparison.Ordinal))
            {
                ShowHint(L.T("Bitte im Feld Kurzform die Kurzform eintragen, unter der die Einträge zusammengeführt werden."), error: true);
                ShortInput.Focus(NavigationMethod.Tab);
                return;
            }
            int count = _list.Entries.Count(e => SenderList.Same(e.Short, old));
            try
            {
                _list.RenameShort(old, target);
            }
            catch (ArgumentException e)
            {
                ShowHint(e.Message, error: true);
                return;
            }
            Refresh(i);
            ShowHint(L.F("„{0}“ mit „{1}“ zusammengeführt: {2} Einträge.", old, target, count), error: false);
        }

        /// <summary>„Aus dem Archiv …“: Absendergruppen des Archivbestands zur Auswahl; neue Absender werden ergänzt, vorhandene bleiben, wie sie sind.</summary>
        async Task FromArchiveAsync()
        {
            if (_busy || _archive is not { } archive) return;
            IReadOnlyList<SenderGroup>? groups;
            _busy = true;
            try
            {
                groups = await archive();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!IsClosed) ShowHint(L.F("Der Archivbestand ließ sich nicht lesen: {0}", ex.Message), error: true);
                return;
            }
            finally
            {
                _busy = false;
            }
            if (IsClosed) return;
            if (groups == null)
            {
                ShowHint(L.T("Noch kein Archivbestand eingelesen – er entsteht beim Speichern des Jobs und bei jedem Lauf."), error: true);
                return;
            }
            if (groups.Count == 0)
            {
                ShowHint(L.T("Im Archiv wurden keine Absender gefunden."), error: false);
                return;
            }
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            if (await OverlayWindow.ShowAsync(owner, new Inbox.SenderSeedDialog(groups)) is not IReadOnlyList<(string Long, string Short)> chosen || IsClosed) return;
            var (added, kept, skipped) = Inbox.SenderSeedDialog.AddNew(_list, chosen);
            Refresh(-1);
            ShowHint(Inbox.SenderSeedDialog.Summary(added, kept, skipped), error: skipped > 0);
            LongInput.Focus(NavigationMethod.Tab);
        }

        // ---- Import / Export ----

        async Task ImportAsync()
        {
            if (_busy) return;
            string? path = await PickFile(false);
            if (path == null || IsClosed) return;
            _busy = true;
            try
            {
                string text = await Task.Run(() => ReadText(path));
                if (IsClosed) return;
                SenderList imported = SenderList.Import(text, out IReadOnlyList<string> problems);
                foreach (SenderList.Item e in imported.All) _list.Add(e.Long, e.Short, e.Term);   // Begriffe („*“) bleiben Begriffe
                Refresh(-1);
                string head = L.F("{0} Einträge übernommen, {1} Zeilen übergangen", imported.All.Count, problems.Count);
                if (problems.Count == 0)
                {
                    ShowHint(head, error: false);
                    return;
                }
                var lines = new List<string> { head + ":" };
                lines.AddRange(problems.Take(MaxProblemsShown));
                if (problems.Count > MaxProblemsShown) lines.Add(L.F("… und {0} weitere", problems.Count - MaxProblemsShown));
                ShowHint(string.Join("\n", lines), error: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                if (!IsClosed) ShowHint(L.F("Die Datei konnte nicht gelesen werden: {0}", ex.Message), error: true);
            }
            finally
            {
                _busy = false;
            }
        }

        /// <summary>Liest die Datei (höchstens <see cref="MaxImportBytes"/>) mit erkannter Kodierung (UTF-8 mit/ohne BOM, UTF-16, sonst ANSI).</summary>
        static string ReadText(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length > MaxImportBytes) throw new IOException(L.T("Die Datei ist zu groß für eine Absenderliste (höchstens 1 MB)."));
            var bytes = new byte[fs.Length];
            fs.ReadExactly(bytes);
            Encoding enc = EncodingDetector.Detect(bytes);
            int skip = bytes.AsSpan().StartsWith(enc.Preamble) ? enc.Preamble.Length : 0;
            return enc.GetString(bytes, skip, bytes.Length - skip);
        }

        async Task ExportAsync()
        {
            if (_busy) return;
            string? path = await PickFile(true);
            if (path == null || IsClosed) return;
            string text = _list.Export();   // Schnappschuss; geschrieben wird im Hintergrund
            _busy = true;
            try
            {
                await Task.Run(() => File.WriteAllText(path, text, new UTF8Encoding(false)));
                if (!IsClosed) ShowHint(L.F("Absenderliste gespeichert: {0}", path), error: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                if (!IsClosed) ShowHint(L.F("Die Absenderliste konnte nicht gespeichert werden: {0}", ex.Message), error: true);
            }
            finally
            {
                _busy = false;
            }
        }

        /// <summary>Dateidialog des Systems für eine Textdatei; liefert ihren lokalen Pfad (sonst null, mit Hinweis).</summary>
        async Task<string?> PickWithSystemAsync(bool save)
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
            var text = new FilePickerFileType(L.T("Absenderliste (Text)")) { Patterns = ["*.txt"], MimeTypes = ["text/plain"] };
            IStorageFile? file = save
                ? await storage.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = L.T("Absenderliste exportieren"),
                    SuggestedFileName = L.T("Absenderliste") + @".txt",
                    DefaultExtension = @"txt",
                    FileTypeChoices = [text],
                    ShowOverwritePrompt = true,
                })
                : (await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = L.T("Absenderliste importieren"),
                    AllowMultiple = false,
                    FileTypeFilter = [text, FilePickerFileTypes.All],
                })).FirstOrDefault();
            if (file == null) return null;
            using (file)
            {
                string? path = file.TryGetLocalPath();
                if (path == null) ShowHint(L.T("Nur Dateien mit einem lokalen Pfad lassen sich verwenden."), error: true);
                return path;
            }
        }
    }
}
