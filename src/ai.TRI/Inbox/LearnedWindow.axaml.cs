using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Aitri.Inbox
{
    /// <summary>
    /// Fenster „Gelernt“ eines Jobs (Konzept 5.7): jede Freigabe aus <see cref="LearnedStore"/> als Zeile – Datum, KI-Vorschlag → Endgültig
    /// (Ordner relativ zur Archivwurzel und Name), Korrektur ja/nein –, neueste zuerst; Einträge einer anderen Archivwurzel sind als „wird nicht
    /// verwendet“ markiert (sie bleiben, bis man sie löscht). Entf bzw. „Löschen“ löscht den gewählten Eintrag einzeln (im Hintergrund, ohne
    /// Rückfrage: es ist nur Gelerntes, keine Datei); Eingabe und Esc schließen. Liest und schreibt nur im Hintergrund.
    /// </summary>
    public partial class LearnedWindow : Overlay
    {
        readonly List<LearnedEntry> _entries = new();
        LearnedStore? _store;
        string _root = "";
        StringComparer _names = StringComparer.OrdinalIgnoreCase;
        bool _busy;

        public LearnedWindow()
        {
            InitializeComponent();
            DeleteButton.Click += (_, _) => _ = DeleteAsync();
            CloseButton.Click += (_, _) => Close(true);
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        }

        /// <param name="jobName">Name des Jobs (Überschrift).</param>
        /// <param name="store">Das Gelernte des Jobs.</param>
        /// <param name="root">Die Archivwurzel des Jobs: Einträge anderer Wurzeln werden nicht verwendet.</param>
        /// <param name="names">Vergleich von Pfaden (<see cref="IFileSystem.NameComparer"/>).</param>
        public LearnedWindow(string jobName, LearnedStore store, string root, StringComparer names) : this()
        {
            _store = store;
            _root = root;
            _names = names;
            Heading.Text = L.F("Gelernt – {0}", jobName);
            _ = LoadAsync();
        }

        // für Tests
        internal IReadOnlyList<string> Lines => EntryList.ItemsSource is IEnumerable<string> l ? l.ToList() : [];
        internal bool Ready { get; private set; }

        public override void FocusInitial()
        {
            if (EntryList.ItemCount > 0 && EntryList.ContainerFromIndex(Math.Max(0, EntryList.SelectedIndex)) is { } row) row.Focus(NavigationMethod.Tab);
            else CloseButton.Focus(NavigationMethod.Tab);
        }

        async Task LoadAsync()
        {
            if (_store is not { } store) return;
            try
            {
                IReadOnlyList<LearnedEntry> all = await Task.Run(store.All);
                _entries.Clear();
                _entries.AddRange(all.OrderByDescending(e => e.TimeUtc));
                ShowHint(_entries.Count == 0 ? L.T("Noch nichts gelernt – das kommt mit den Freigaben in der Vorschlagsliste.") : "", error: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowHint(L.F("Das Gelernte ließ sich nicht lesen: {0}", e.Message), error: true);
            }
            int at = EntryList.SelectedIndex;
            EntryList.ItemsSource = _entries.Select(Line).ToList();
            EntryList.SelectedIndex = _entries.Count == 0 ? -1 : Math.Clamp(at, 0, _entries.Count - 1);
            DeleteButton.IsEnabled = _entries.Count > 0;
            if (!Ready && _entries.Count > 0)
                Dispatcher.UIThread.Post(() =>
                {
                    // erstes Laden: die Liste bekommt den Fokus, wenn er noch auf dem Ausgangsknopf steht
                    if (!IsClosed && CloseButton.IsFocused && EntryList.ContainerFromIndex(Math.Max(0, EntryList.SelectedIndex)) is { } row) row.Focus(NavigationMethod.Tab);
                }, DispatcherPriority.Loaded);
            Ready = true;
        }

        string Line(LearnedEntry e)
        {
            string date = e.TimeUtc.ToLocalTime().ToString(@"g", FileColumns.Culture);
            string line = date + " · " + FsPath.Combine(e.KiFolder, e.KiName) + " → " + FsPath.Combine(e.FinalFolder, e.FinalName) + " · "
                + (e.Corrected ? L.T("Korrektur: ja") : L.T("Korrektur: nein"));
            bool otherRoot = !_names.Equals(FsPath.Normalize(e.Root.Trim()), FsPath.Normalize(_root.Trim()));
            return otherRoot ? line + " · " + L.T("andere Archivwurzel – wird nicht verwendet") : line;
        }

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Key != Key.Delete || !EntryList.IsKeyboardFocusWithin) return;
            _ = DeleteAsync();
            e.Handled = true;
        }

        async Task DeleteAsync()
        {
            int i = EntryList.SelectedIndex;
            if (_busy || _store is not { } store || i < 0 || i >= _entries.Count) return;
            LearnedEntry gone = _entries[i];
            _busy = true;
            try
            {
                await Task.Run(() => store.Remove(gone.Sha));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowHint(L.F("Der Eintrag ließ sich nicht löschen: {0}", e.Message), error: true);
                return;
            }
            finally
            {
                _busy = false;
            }
            if (IsClosed) return;
            CloseButton.Focus(NavigationMethod.Tab);   // die Zeile verschwindet: der Fokus bleibt im Fenster (Esc, Eingabe)
            await LoadAsync();
            ShowHint(L.F("Gelöscht: {0}", FsPath.Combine(gone.FinalFolder, gone.FinalName)), error: false);
            // die neue Zeile gibt es erst nach dem nächsten Anordnen
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsClosed && EntryList.SelectedIndex >= 0) EntryList.ContainerFromIndex(EntryList.SelectedIndex)?.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }

        void ShowHint(string text, bool error)
        {
            HintBlock.Text = text;
            HintBlock.Classes.Set(RenameRowView.ErrorClass, error);
        }
    }
}
