using System;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Aitri
{
    /// <summary>
    /// Hauptfenster, zweiter Teil: Befehlszeile, F-Tasten-Leiste (folgt den gedrückten Umschalttasten und der Verfügbarkeit der Befehle)
    /// und Überlagerungen (Palette, Schnellsprung, Laufwerksmenü, Musterabfrage, Dialoge der Dateioperationen, Umbenennen in der Liste;
    /// solange eine offen ist, gehört ihr die Tastatur) – samt dem, was <see cref="UiHost"/> davon braucht.
    /// </summary>
    public partial class MainWindow
    {
        bool _barRefreshPosted;

        void InitBars(AppRuntime rt, KeyRouter router)
        {
            Overlays.Closed += FocusMain;   // die Liste des aktiven Panels bzw. die offene Vergleichsansicht
            Overlays.Notice = text => ShowMessage(text, error: false);
            AddHandler(KeyDownEvent, OnOverlayGuard, RoutingStrategies.Tunnel);
            FKeys.Init(rt.Commands, () => router.Keys, NewContext, id =>
            {
                ActivePanel.FocusList();   // der Klick hat der Liste den Fokus womöglich genommen; der Befehl wirkt auf die aktive Seite
                router.Execute(id);
            }, () => ActivePanel.FocusList());
            CmdLine.Init(() => router.Keys, RunCommandLineAsync, router.Execute, () => ActivePanel.FocusList());
            // Umschalttasten fürs Fenster beobachten, auch wenn ein Textfeld oder ein Befehl die Taste schon behandelt hat
            AddHandler(KeyDownEvent, OnModifierKey, RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(KeyUpEvent, OnModifierKey, RoutingStrategies.Tunnel, handledEventsToo: true);
            Deactivated += (_, _) => FKeys.Modifiers = Mods.None;   // losgelassen, während ein anderes Fenster vorn war
            // Cursor und Markierung ändert die Liste auch selbst (Pfeile, Maus): danach prüft die Leiste die Verfügbarkeit neu. Beobachtet
            // wird beim Eintreffen; die Prüfung läuft als eigener Auftrag erst, wenn die Taste bzw. der Klick ganz verarbeitet ist.
            AddHandler(KeyDownEvent, (_, _) => ScheduleBarRefresh(), RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(PointerReleasedEvent, (_, _) => ScheduleBarRefresh(), RoutingStrategies.Tunnel, handledEventsToo: true);
            // Zurück/Vor-Tasten der Maus: auch dort, wo die Liste Klicks selbst behandelt
            AddHandler(PointerPressedEvent, OnMouseNavButton, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        const string BackCommand = "nav.back", ForwardCommand = "nav.forward";

        /// <summary>
        /// Zurück-/Vor-Taste der Maus (XButton1/XButton2): nav.back bzw. nav.forward auf dem Panel unter dem Mauszeiger; liegt er über dem
        /// anderen Panel, wird dieses zuerst aktiv (wie ein Linksklick). Ohne Verlauf meldet der Befehl den Grund wie bei der Taste. Solange
        /// eine Überlagerung offen ist, tut die Taste nichts und wird verschluckt (auch ein Klick auf eine Zeile der Palette bliebe sonst wirksam);
        /// bei der Bearbeitung einer Pfadleiste oder solange ein Textfeld (z. B. die Befehlszeile) den Fokus hat, tut sie nichts, das Ereignis
        /// bleibt unbehandelt (die Liste ignoriert diese Tasten, nimmt also nicht den Fokus). Auf dem Mac gibt es die Tasten nicht – nur Zusatz.
        /// </summary>
        void OnMouseNavButton(object? sender, PointerPressedEventArgs e)
        {
            PointerPointProperties p = e.GetCurrentPoint(this).Properties;
            string? command = p.IsXButton1Pressed ? BackCommand : p.IsXButton2Pressed ? ForwardCommand : null;
            if (command == null || _router == null) return;
            if (Overlays.Current != null)
            {
                e.Handled = true;   // der Überlagerung gehört alles: weder die Liste noch eine Zeile oder der Hintergrund der Überlagerung sehen die Taste
                return;
            }
            if (LeftPanel.IsPathEditing || RightPanel.IsPathEditing) return;
            if (FocusManager?.GetFocusedElement() is TextBox) return;   // Befehlszeile oder anderes Textfeld: Fokus und Eingabe bleiben unberührt
            FilePanel? under = PanelUnder(e);
            e.Handled = true;
            under?.FocusList();   // macht das Panel aktiv, wenn es das nicht schon ist
            _router.Execute(command);
        }

        /// <summary>Das Panel unter dem Mauszeiger; null, wenn er über keinem liegt (dann gilt das aktive).</summary>
        FilePanel? PanelUnder(PointerEventArgs e)
        {
            foreach (FilePanel panel in new[] { LeftPanel, RightPanel })
                if (new Rect(panel.Bounds.Size).Contains(e.GetPosition(panel))) return panel;
            return null;
        }

        /// <summary>
        /// Solange eine Überlagerung offen ist, gehören ihr alle Tasten. Hat ihr etwas den Fokus genommen, holt der nächste Tastendruck
        /// ihn zurück (sein Text kommt danach dort an), Esc schließt sie; die Taste selbst erreicht nichts dahinter.
        /// </summary>
        void OnOverlayGuard(object? sender, KeyEventArgs e)
        {
            if (Overlays.Current is not { } overlay || overlay.IsKeyboardFocusWithin) return;
            if (e.Key == Key.Escape) overlay.RequestCancel();
            else overlay.FocusInitial();
            e.Handled = true;
        }

        /// <summary>Verfügbarkeit der F-Tasten neu prüfen – einmal, sobald der UI-Thread frei ist (nicht je Tastenwiederholung).</summary>
        void ScheduleBarRefresh()
        {
            if (_barRefreshPosted) return;
            _barRefreshPosted = true;
            Dispatcher.UIThread.Post(() =>
            {
                _barRefreshPosted = false;
                FKeys.Refresh();
            }, DispatcherPriority.Background);
        }

        /// <summary>Die geltende Tastenbelegung.</summary>
        internal KeyMap Keys => _router!.Keys;

        /// <summary>Führt einen Befehl über die Registry aus (wie per Taste).</summary>
        internal void Execute(string id) => _router!.Execute(id);

        /// <summary>Zeigt eine Überlagerung; danach bekommt die Liste des aktiven Panels den Fokus zurück.</summary>
        internal Task<object?> ShowOverlayAsync(Overlay overlay) => Overlays.ShowAsync(overlay);

        /// <summary>Befehlszeile mit Fokus; <paramref name="insert"/> kommt an die Einfügemarke.</summary>
        internal void FocusCommandLine(string? insert) => CmdLine.FocusInput(insert);

        /// <summary>Legt <paramref name="c"/> oben links in das Panel der Seite (für das Laufwerksmenü).</summary>
        internal void AnchorToPanel(Control c, Side side)
        {
            FilePanel panel = side == Side.Left ? LeftPanel : RightPanel;
            const double inset = 8;
            Point at = panel.TranslatePoint(new Point(inset, inset), Overlays) ?? new Point(inset, inset);
            c.HorizontalAlignment = HorizontalAlignment.Left;
            c.VerticalAlignment = VerticalAlignment.Top;
            c.Margin = new Thickness(at.X, at.Y, 0, 0);
            c.Width = Math.Clamp(panel.Bounds.Width - 2 * inset, 260, 480);
            c.MaxHeight = Math.Max(160, panel.Bounds.Height - 2 * inset);
        }

        /// <summary>Legt das Feld zum Umbenennen über den Namen der Cursorzeile des aktiven Panels (sonst oben in dessen Liste).</summary>
        internal void AnchorToCursor(InlineRename editor)
        {
            FilePanel panel = ActivePanel;
            UpdateLayout();
            Rect at = panel.CursorNameRect(Overlays)
                ?? new Rect(panel.TranslatePoint(new Point(8, 8), Overlays) ?? new Point(8, 8), new Size(Math.Max(200, panel.Bounds.Width - 16), 24));
            editor.Margin = new Thickness(at.X, at.Y, 0, 0);
            editor.Width = Math.Max(160, at.Width);
            editor.RowHeight = at.Height;
            editor.SetFont(panel.FileList.FontFamily, panel.FileList.FontSize);
        }

        /// <summary>app.queue: Liste der Aufträge ausklappen und fokussieren; ohne Aufträge nur eine Meldung.</summary>
        internal void ShowQueue()
        {
            if (!Queue.ShowList()) ShowMessage(L.T("Keine Aufträge."), error: false);
        }

        /// <summary>Enter in der Befehlszeile: nicht auf dem UI-Thread – das Starten im Ordner eines Netzlaufwerks kann hängen.</summary>
        Task<bool> RunCommandLineAsync(string text)
        {
            CommandContext c = NewContext();
            return Task.Run(() => FileCommands.RunCommandLine(c, text));
        }

        /// <summary>F-Tasten-Leiste: Belegung der gedrückten Umschalttasten (die Taste selbst zählt beim Drücken schon, beim Loslassen nicht mehr).</summary>
        void OnModifierKey(object? sender, KeyEventArgs e)
        {
            Mods mods = AvaloniaKeys.ToMods(e.KeyModifiers);
            Mods own = e.Key switch
            {
                Key.LeftShift or Key.RightShift => Mods.Shift,
                Key.LeftCtrl or Key.RightCtrl => Mods.Ctrl,
                Key.LeftAlt or Key.RightAlt => Mods.Alt,
                Key.LWin or Key.RWin => Mods.Meta,
                _ => Mods.None,
            };
            if (own != Mods.None) mods = e.RoutedEvent == KeyDownEvent ? mods | own : mods & ~own;
            FKeys.Modifiers = mods;
        }
    }
}
