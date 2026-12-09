using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;

namespace Aitri.Views
{
    /// <summary>
    /// Eine Seite des Hauptfensters: Pfad, Einträge und Zustand des aktiven Tabs. Einfache Liste; Tasten, die Befehle sind,
    /// leitet das Hauptfenster vorher ab – hier bleiben nur Pfeile, Bild↑/↓, Pos1/Ende für den Cursor.
    /// </summary>
    public partial class FilePanel : UserControl
    {
        const string ActiveClass = "active", ErrorClass = "error";
        PanelTab? _tab;
        bool _showing;   // die Liste wird gerade aus der Ansicht gesetzt: deren Auswahlwechsel ist kein Cursorwechsel

        public FilePanel()
        {
            InitializeComponent();
            // beim Freigeben eines Containers kommt null
            List.ItemTemplate = new FuncDataTemplate<FileItem?>((item, _) => new TextBlock { Text = item == null ? "" : RowText(item) }, supportsRecycling: false);
            List.SelectionChanged += (_, _) => OnSelectionChanged();
            List.GotFocus += (_, _) => Activated?.Invoke();
            List.DoubleTapped += (_, _) => ItemActivated?.Invoke();
        }

        /// <summary>Das Panel hat den Fokus bekommen (Klick oder Tastatur).</summary>
        public event Action? Activated;

        /// <summary>Doppelklick auf einen Eintrag.</summary>
        public event Action? ItemActivated;

        public bool ListHasFocus => List.IsKeyboardFocusWithin;

        /// <summary>Zeigt den Tab: Pfad, Lade-, Fehler- oder Filterzeile, Einträge und Cursor; <paramref name="isActive"/> hebt den Rahmen hervor.</summary>
        public void Show(PanelTab tab, bool isActive)
        {
            _showing = true;
            try
            {
                _tab = tab;
                DirectoryView v = tab.View;
                SetActive(isActive);
                PathText.Text = tab.Path;
                string? state = tab.State switch
                {
                    LoadState.Loading or LoadState.Slow => L.T("Wird gelesen …"),
                    LoadState.Failed => tab.Error,
                    _ => v.Filter.Length > 0 ? L.F("Filter: {0}", v.Filter) : null,
                };
                StateText.Text = state;
                StateText.IsVisible = state != null;
                StateText.Classes.Set(ErrorClass, tab.State == LoadState.Failed);
                // eine Momentaufnahme: die Ansicht ändert ihre Liste an Ort und Stelle
                List.ItemsSource = v.Visible.ToArray();
                List.SelectedIndex = v.Visible.Count == 0 ? -1 : v.Cursor;
            }
            finally { _showing = false; }
        }

        /// <summary>Hebt den Rahmen hervor, ohne die Liste neu aufzubauen (ein laufender Klick in die Liste bleibt gültig).</summary>
        public void SetActive(bool isActive) => Frame.Classes.Set(ActiveClass, isActive);

        /// <summary>
        /// Fokus auf den Eintrag unter dem Cursor (die Zeile wird dafür erzeugt und sichtbar gemacht). Ohne Zeilen bekommt die Liste
        /// selbst den Fokus, aber nur, wenn der Ordner fertig geladen (leer) oder gescheitert ist – während des Ladens folgt der Fokus
        /// der ersten Zeile; die leere Liste vorher zu fokussieren hielte das erste Bild beim Start spürbar auf.
        /// </summary>
        public void FocusList()
        {
            int i = List.SelectedIndex;
            if (i >= 0)
            {
                List.ScrollIntoView(i);
                if (List.ContainerFromIndex(i) is Control row)
                {
                    row.Focus(NavigationMethod.Directional);
                    return;
                }
            }
            if (_tab != null && List.ItemCount == 0 && (_tab.State == LoadState.Failed || (_tab.State == LoadState.Idle && _tab.History.Count > 0)))
            {
                List.Focusable = true;   // eine Liste ohne Zeilen ist sonst nicht fokussierbar
                List.Focus(NavigationMethod.Directional);
            }
        }

        void OnSelectionChanged()
        {
            if (_showing || _tab == null || List.SelectedIndex < 0) return;
            _tab.View.Cursor = List.SelectedIndex;
        }

        /// <summary>"■ " markiert, "▸ " Ordner.</summary>
        static string RowText(FileItem item)
            => (item.Marked ? "■ " : "") + (item.Entry.IsDir && !item.IsParent ? "▸ " : "") + item.Entry.Name;
    }
}
