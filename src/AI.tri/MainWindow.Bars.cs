using System;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace Aitri
{
    /// <summary>
    /// Hauptfenster, zweiter Teil: Befehlszeile, F-Tasten-Leiste (folgt den gedrückten Umschalttasten) und Überlagerungen
    /// (Palette, Schnellsprung, Laufwerksmenü, Musterabfrage) – samt dem, was <see cref="UiHost"/> davon braucht.
    /// </summary>
    public partial class MainWindow
    {
        void InitBars(AppRuntime rt, KeyRouter router)
        {
            Overlays.Closed += () => ActivePanel.FocusList();
            FKeys.Init(rt.Commands, () => router.Keys, id =>
            {
                ActivePanel.FocusList();   // der Klick hat der Liste den Fokus womöglich genommen; der Befehl wirkt auf die aktive Seite
                router.Execute(id);
            });
            CmdLine.Init(() => router.Keys, RunCommandLineAsync, router.Execute, () => ActivePanel.FocusList());
            // Umschalttasten fürs Fenster beobachten, auch wenn ein Textfeld oder ein Befehl die Taste schon behandelt hat
            AddHandler(KeyDownEvent, OnModifierKey, RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(KeyUpEvent, OnModifierKey, RoutingStrategies.Tunnel, handledEventsToo: true);
            Deactivated += (_, _) => FKeys.Modifiers = Mods.None;   // losgelassen, während ein anderes Fenster vorn war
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
