using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Aitri.Viewer
{
    /// <summary>
    /// Eingebauter Betrachter (F3, Umschalt+F3) als eigenes Fenster mit einer <see cref="ViewerView"/>. Tasten: 1 / 2 / 3 Text / Hex / Bild,
    /// W Zeilenumbruch, F7 (Mac: Cmd+F) Suchzeile, darin Enter sucht (nochmals Enter: weiter), Umschalt+F7 (Cmd+G) weitersuchen, N / P
    /// nächste / vorige Datei des Panels, + / − / 0 zoomen bzw. einpassen (Bild; auch Strg+Mausrad), Esc schließt die offene Suchzeile,
    /// sonst das Fenster. Was in der Suchzeile getippt wird, gehört ihr (N, P, W, Ziffern wirken dort nicht als Befehl). Lage und Größe stehen in der
    /// Sitzung (<see cref="SessionState.Viewer"/>) und gelten für das nächste Betrachterfenster. Aus einem Suchergebnis
    /// (<see cref="ViewerOptions"/>): PDF/.docx als Dokumenttext, der Suchbegriff in der Suchzeile, das erste Vorkommen markiert; F7 öffnet die
    /// gefüllte Zeile wieder und springt gleich weiter.
    /// </summary>
    public partial class ViewerWindow : Window
    {
        readonly IReadOnlyList<string> _files = Array.Empty<string>();
        readonly CancellationTokenSource _closed = new();
        readonly SessionState? _session;
        readonly ViewerOptions? _options;
        int _index;
        string? _lastSearch;
        WindowBox _normal = new();     // Lage und Größe im Zustand "normal" (nicht maximiert)
        bool _wasMaximized;

        /// <summary>Nur für den XAML-Lader und den Designer.</summary>
        public ViewerWindow()
        {
            InitializeComponent();
            bool mac = KeyDisplay.Mac;
            KeyChord find = mac ? new KeyChord(Mods.Meta, "F") : new KeyChord(Mods.None, "F7");
            KeyChord next = mac ? new KeyChord(Mods.Meta, "G") : new KeyChord(Mods.Shift, "F7");
            HintText.Text = L.F("1 / 2 / 3: Text / Hex / Bild · W: Umbruch · {0}: Suchen · {1}: weitersuchen · N / P: nächste / vorige Datei · + / − / 0: Zoom · Esc: schließen",
                find.Display(mac), next.Display(mac));
            SearchLabel.Target = SearchBox;
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        }

        /// <param name="fs">Zum Lesen der Dateien.</param>
        /// <param name="files">Die Dateien des Panels (vollständige Pfade, Panelreihenfolge); N / P blättern darin.</param>
        /// <param name="index">Die zuerst gezeigte.</param>
        /// <param name="session">Lage und Größe kommen aus <see cref="SessionState.Viewer"/> und werden dort fortgeschrieben.</param>
        /// <param name="options">
        /// Aus einem Suchergebnis (Konzept 5.3): PDF/.docx als Dokumenttext; der Suchbegriff steht in der Suchzeile, das erste Vorkommen ist
        /// markiert, Enter bzw. Umschalt+F7 (Cmd+G) springt weiter, F7 (Cmd+F) öffnet die Zeile wieder und springt in einem Druck weiter (F28).
        /// </param>
        public ViewerWindow(IFileSystem fs, IReadOnlyList<string> files, int index, SessionState session, ViewerOptions? options = null) : this()
        {
            _options = options;
            if (options?.DocumentPages != null)
            {
                // aus einem Suchergebnis: 4 zeigt wieder den Dokumenttext (nach 1 / 2 / 3)
                bool mac = KeyDisplay.Mac;
                HintText.Text = L.F("1 / 2 / 3 / 4: Text / Hex / Bild / Dokumenttext · W: Umbruch · {0}: Suchen · {1}: weitersuchen · N / P: nächste / vorige Datei · + / − / 0: Zoom · Esc: schließen",
                    (mac ? new KeyChord(Mods.Meta, "F") : new KeyChord(Mods.None, "F7")).Display(mac),
                    (mac ? new KeyChord(Mods.Meta, "G") : new KeyChord(Mods.Shift, "F7")).Display(mac));
            }
            _files = files;
            _index = Math.Clamp(index, 0, Math.Max(0, files.Count - 1));
            _session = session;
            View.Init(fs);
            ApplyPlacement(session.Viewer);
            Opened += (_, _) =>
            {
                View.FocusContent();
                _ = LoadAsync();
            };
            PositionChanged += (_, _) => RememberLater();
            Closing += (_, _) => Remember();
            Closed += (_, _) =>
            {
                _closed.Cancel();
                View.Clear();
                // aus einem zip: die Kopie im Temp-Ordner freigeben (erst jetzt, die Datei ist nicht mehr offen)
                try { options?.Closed?.Invoke(); }
                catch (Exception ex) { Trace.TraceError(@"Betrachter: Freigeben warf " + ex); }
            };
        }

        /// <summary>Die gezeigte Datei.</summary>
        public string CurrentPath => _files.Count > 0 ? _files[_index] : "";

        // ---- Dateien ----

        async Task LoadAsync()
        {
            if (_files.Count == 0)
            {
                Close();
                return;
            }
            string path = _files[_index];
            Title = L.F("{0} – Betrachter", FsPath.Name(path));
            FileText.Text = _options?.Shown ?? path;   // aus einem zip: der Pfad im Archiv, nicht die Kopie im Temp-Ordner
            PositionText.Text = (_index + 1).ToString(CultureInfo.CurrentCulture) + " / " + _files.Count.ToString(CultureInfo.CurrentCulture);
            try
            {
                await View.ShowAsync(path, _closed.Token, _options?.DocumentPages);
                // aus einem Suchergebnis: der Begriff in der Suchzeile, das erste Vorkommen markiert (Enter springt weiter)
                if (_options?.FindText is { Length: > 0 } find && !_closed.IsCancellationRequested && string.Equals(CurrentPath, path, StringComparison.Ordinal))
                {
                    SearchBox.Text = find;
                    SearchBar.IsVisible = true;
                    await FindAsync(next: false);
                    if (SearchBar.IsVisible)
                    {
                        SearchBox.Focus(NavigationMethod.Tab);
                        SearchBox.CaretIndex = find.Length;
                    }
                }
            }
            catch (Exception ex)
            {
                // ShowAsync meldet selbst; was sonst scheitert, darf nicht unbeobachtet verloren gehen
                Trace.TraceError("Betrachter: " + ex);
            }
        }

        /// <summary>N / P: nächste bzw. vorige Datei; am Ende bleibt die Datei, mit Hinweis.</summary>
        void Step(int delta)
        {
            int next = _index + delta;
            if (next < 0 || next >= _files.Count)
            {
                InfoText.Text = delta > 0 ? L.T("Letzte Datei") : L.T("Erste Datei");
                return;
            }
            _index = next;
            InfoText.Text = "";
            _ = LoadAsync();
        }

        // ---- Suche ----

        void ShowSearch()
        {
            SearchBar.IsVisible = true;
            SearchBox.Focus(NavigationMethod.Tab);
            SearchBox.SelectAll();
        }

        void HideSearch()
        {
            SearchBar.IsVisible = false;
            View.FocusContent();
        }

        /// <summary>Sucht den Text der Suchzeile (ohne Text: Suchzeile öffnen); <paramref name="next"/>: ab dem letzten Treffer weiter.</summary>
        async Task FindAsync(bool next)
        {
            string text = SearchBox.Text ?? "";
            if (text.Length == 0)
            {
                ShowSearch();
                return;
            }
            _lastSearch = text;
            InfoText.Text = L.T("Suche …");
            try
            {
                string? info = await View.FindAsync(text, next);
                InfoText.Text = info ?? "";
            }
            catch (Exception ex)
            {
                Trace.TraceError("Betrachter, Suche: " + ex);
                InfoText.Text = "";
            }
        }

        // ---- Tasten ----

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Handled) return;
            KeyModifiers m = e.KeyModifiers;
            bool none = m == KeyModifiers.None, shift = m == KeyModifiers.Shift, cmd = m is KeyModifiers.Control or KeyModifiers.Meta;
            bool findNext = (e.Key == Key.F7 && shift) || (e.Key == Key.G && cmd);
            if (SearchBox.IsKeyboardFocusWithin)
            {
                // alles andere gehört der Eingabezeile (getippte Buchstaben, Ziffern, Pfeile)
                if (e.Key == Key.Enter && none) _ = FindAsync(next: string.Equals(SearchBox.Text, _lastSearch, StringComparison.Ordinal));
                else if (e.Key == Key.Escape && none) HideSearch();
                else if (findNext) _ = FindAsync(next: true);
                // M5: F7 (Cmd+F) in der gefüllten Zeile springt weiter wie aus dem Inhalt
                else if (((e.Key == Key.F7 && none) || (e.Key == Key.F && cmd)) && !string.IsNullOrEmpty(SearchBox.Text)) _ = FindAsync(next: true);
                else return;
                e.Handled = true;
                return;
            }
            if (findNext) _ = FindAsync(next: true);
            else if ((e.Key == Key.F7 && none) || (e.Key == Key.F && cmd))
            {
                // F28: aus einem Suchergebnis öffnet F7 die gefüllte Zeile und springt in einem Druck weiter
                bool prefilled = _options?.FindText != null && !string.IsNullOrEmpty(SearchBox.Text);
                ShowSearch();
                if (prefilled) _ = FindAsync(next: true);
            }
            else if (e.Key == Key.Escape && none)
            {
                if (SearchBar.IsVisible) HideSearch();
                else Close();
            }
            else if (shift && e.Key == Key.OemPlus) View.ZoomIn();   // „+“ mit Umschalt (US-Tastatur)
            else if (!none) return;
            else switch (e.Key)
            {
                case Key.D1 or Key.NumPad1: _ = View.SetModeAsync(ViewerKind.Text); break;
                case Key.D2 or Key.NumPad2: _ = View.SetModeAsync(ViewerKind.Hex); break;
                case Key.D3 or Key.NumPad3: _ = View.SetModeAsync(ViewerKind.Image); break;
                case Key.D4 or Key.NumPad4: _ = View.SetModeAsync(ViewerKind.Document); break;   // M6: nur mit Dokumenttext

                case Key.W: View.Wrap = !View.Wrap; break;
                case Key.N: Step(1); break;
                case Key.P: Step(-1); break;
                case Key.OemPlus or Key.Add: View.ZoomIn(); break;
                case Key.OemMinus or Key.Subtract: View.ZoomOut(); break;
                case Key.D0 or Key.NumPad0: View.ZoomFit(); break;
                default: return;
            }
            e.Handled = true;
        }

        // ---- Lage und Größe ----

        void ApplyPlacement(WindowBox? box)
        {
            if (box == null) return;   // erstes Mal: Standardgröße, mittig über dem Hauptfenster
            if (double.IsFinite(box.Width) && box.Width >= MinWidth) Width = box.Width;
            if (double.IsFinite(box.Height) && box.Height >= MinHeight) Height = box.Height;
            if (IsOnScreen(box.X, box.Y))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint((int)box.X, (int)box.Y);
            }
            if (box.Maximized) WindowState = WindowState.Maximized;
            _normal = new WindowBox { X = box.X, Y = box.Y, Width = Width, Height = Height };
            _wasMaximized = box.Maximized;
        }

        /// <summary>Liegt der obere Rand (zum Greifen) auf einem Bildschirm? Sonst öffnet das Fenster mittig über dem Hauptfenster.</summary>
        bool IsOnScreen(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y) || Math.Abs(x) > 1e6 || Math.Abs(y) > 1e6) return false;
            var top = new PixelRect((int)x, (int)y, 160, 32);
            return Screens.All.Any(s => s.WorkingArea.Intersects(top));
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == WindowStateProperty && WindowState != WindowState.Minimized)
            {
                _wasMaximized = WindowState == WindowState.Maximized;
                RememberLater();
            }
            else if (change.Property == ClientSizeProperty) RememberLater();
        }

        /// <summary>Erst nach dem laufenden Fensterereignis (beim Maximieren ändern sich Größe und Lage vor dem Zustand).</summary>
        void RememberLater() => Dispatcher.UIThread.Post(Remember, DispatcherPriority.Background);

        /// <summary>Lage und Größe in die Sitzung (gespeichert wird sie beim Beenden mit den übrigen Sitzungsdaten).</summary>
        void Remember()
        {
            if (_session == null) return;
            if (WindowState == WindowState.Normal && ClientSize.Width > 0 && ClientSize.Height > 0)
                _normal = new WindowBox { X = Position.X, Y = Position.Y, Width = ClientSize.Width, Height = ClientSize.Height };
            bool max = WindowState == WindowState.Maximized || (WindowState == WindowState.Minimized && _wasMaximized);
            _session.Viewer = new WindowBox { X = _normal.X, Y = _normal.Y, Width = _normal.Width, Height = _normal.Height, Maximized = max };
        }
    }
}
