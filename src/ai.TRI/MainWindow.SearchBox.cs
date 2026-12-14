using Avalonia.Input;

namespace Aitri
{
    /// <summary>
    /// Hauptfenster: das Suchfeld oben rechts (wie im Explorer). Enter sucht im Ordner des aktiven Tabs samt Unterordnern nach Namen bzw. mit
    /// „Inhalt“ im Dateitext (<see cref="SearchCommands.QuickSearch"/>), das Ergebnis erscheint als Liste; Esc leert das Feld und gibt den Fokus
    /// an die Liste zurück. Der Hinweistext nennt den Ordner, in dem gesucht würde. Von der Befehlssuche („Befehl suchen …“, Strg+P) unterscheidet
    /// es die Lupe und der Text. Ohne Suche (Leser-Fenster) ausgeblendet. UI-Thread.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>Schmaler als das, und das Suchfeld wird ausgeblendet.</summary>
        public const double SearchBoxMinWindowWidth = 980;

        void InitSearchBox()
        {
            SearchBox.AddHandler(KeyDownEvent, OnSearchBoxKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            SearchBox.GotFocus += (_, _) => RefreshSearchBoxHint();
            RefreshSearchBoxHint();
            UpdateSearchBoxVisibility();
        }

        void UpdateSearchBoxVisibility()
        {
            if (SearchBoxHost is null) return;
            SearchBoxHost.IsVisible = _rt?.Services.Search != null && ClientSize.Width >= SearchBoxMinWindowWidth;
        }

        /// <summary>„In ‹Ordner› suchen“ – der Ordner des aktiven Tabs (bei einem Ergebnis des Suchfelds dessen Ausgangsordner).</summary>
        void RefreshSearchBoxHint()
        {
            if (_rt == null || SearchBox is null) return;
            PanelTab tab = _rt.Ws.Active.Active;
            string folder = tab.List is SearchSource { FromBox: true, BaseDir: { } b } ? b : tab.Path;
            string name = FsPath.Name(folder);
            SearchBox.PlaceholderText = L.F("In {0} suchen", name.Length > 0 ? name : folder);
        }

        /// <summary>Befehl search.box: Fokus ins Suchfeld, Text markiert.</summary>
        internal void FocusSearchBox()
        {
            if (!SearchBoxHost.IsVisible) return;
            RefreshSearchBoxHint();
            SearchBox.Focus(NavigationMethod.Tab);
            SearchBox.SelectAll();
        }

        void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Enter:
                    e.Handled = true;
                    if (SearchCommands.QuickSearch(NewContext(false), SearchBox.Text ?? "", SearchContentToggle.IsChecked == true))
                    {
                        SyncPanels();
                        ActivePanel.FocusList();
                    }
                    break;
                case Key.Escape:
                    e.Handled = true;
                    SearchBox.Text = "";
                    ActivePanel.FocusList();
                    break;
            }
        }
    }
}
