using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Zeigt eine <see cref="Overlay"/> in einem eigenen modalen Fenster über dem Hauptfenster – für Dialoge, die eine offene Überlagerung nicht
    /// verdrängen dürfen: die Rückfrage vor dem Senden an die KI kommt aus der Palette oder dem Mehrfach-Umbenennen, der Anbieter-Dialog aus den
    /// Einstellungen. Die Überlagerung behält ihr Verhalten (Esc, Standardknopf, Enter auf Kästchen, Tab bleibt innen, Eingabesperre); ihr
    /// Ergebnis schließt das Fenster, Schließen des Fensters heißt Abbrechen.
    /// </summary>
    public sealed class OverlayWindow : Window
    {
        public OverlayWindow(Overlay overlay)
        {
            Overlay = overlay;
            Title = AppInfo.Name;
            SizeToContent = SizeToContent.WidthAndHeight;
            CanResize = false;
            CanMinimize = false;
            CanMaximize = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Bind(BackgroundProperty, this.GetResourceObservable(@"AitriWindowBackground"));
            overlay.Margin = new Thickness(12);
            overlay.HorizontalAlignment = HorizontalAlignment.Stretch;
            overlay.VerticalAlignment = VerticalAlignment.Stretch;
            Content = overlay;
            Opened += (_, _) => overlay.FocusInitial();
            // HasUnsaved zuerst: eine saubere Überlagerung darf sich immer schließen (DismissByPointer würde sie sonst selbst abbrechen)
            // Titelleiste mit ungespeicherten Änderungen: bleibt offen, der Hinweis sagt wie weiter (Esc/„Abbrechen“ verwerfen bewusst)
            Closing += (_, e) =>
            {
                if (e.CloseReason == WindowCloseReason.WindowClosing && !overlay.IsClosed && overlay.HasUnsaved && overlay.DismissByPointer(null)) e.Cancel = true;
            };
            Closed += (_, _) => overlay.Cancel();   // über die Titelleiste geschlossen: abgebrochen (hat sie schon ein Ergebnis, bleibt es)
            _ = CloseWhenDoneAsync();
        }

        /// <summary>Die gezeigte Überlagerung.</summary>
        public Overlay Overlay { get; }

        /// <summary>Zeigt <paramref name="overlay"/> modal über <paramref name="owner"/> und liefert ihr Ergebnis (null = abgebrochen).</summary>
        public static async Task<object?> ShowAsync(Window owner, Overlay overlay)
        {
            var w = new OverlayWindow(overlay);
            await w.ShowDialog(owner);
            return await overlay.Result;
        }

        async Task CloseWhenDoneAsync()
        {
            await Overlay.Result;
            if (IsVisible) Close();
        }
    }
}
