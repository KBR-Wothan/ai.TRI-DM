using System;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Dialoge heben sich ab: hinter einem Dialog ist das Fenster abgedunkelt (Farbe aus dem Thema), leichte Auswahlen am Ort lassen es
    /// hell; nach dem Schließen ist die Fläche wieder durchsichtig. Ohne Hauptfenster.
    /// </summary>
    public sealed class OverlayHostTests
    {
        sealed class Light : Overlay
        {
            public override bool DimsBackground => false;
        }

        static (Window, OverlayHost) Host()
        {
            var host = new OverlayHost();
            var w = new Window { Width = 400, Height = 300, Content = host };
            w.Show();
            return (w, host);
        }

        [AvaloniaFact]
        public void Dialog_DimsBehind_UntilClosed()
        {
            var (w, host) = Host();
            var dialog = new Overlay { Content = new TextBlock { Text = "x" } };
            Task<object?> shown = host.ShowAsync(dialog);
            Pump.Until(() => true);
            Assert.True(host.IsDimmed);
            Assert.True(host.Background is ISolidColorBrush { Color.A: > 0x40 }, "abgedunkelt");
            Assert.Equal(OverlayHost.FadeIn, Assert.IsType<Avalonia.Animation.DoubleTransition>(Assert.Single(dialog.Transitions!)).Duration);

            dialog.Cancel();
            Pump.Until(() => shown.IsCompleted);
            Assert.False(host.IsDimmed);
            Assert.Same(Brushes.Transparent, host.Background);
            Assert.False(host.IsHitTestVisible);
            w.Close();
        }

        [AvaloniaFact]
        public void LightOverlay_NoDim_DialogAfterwardsDims()
        {
            var (w, host) = Host();
            var light = new Light();
            Task<object?> first = host.ShowAsync(light);
            Pump.Until(() => true);
            Assert.False(host.IsDimmed);

            // ein Dialog verdrängt die leichte Auswahl: jetzt abgedunkelt, nach dem Schließen nicht mehr
            var dialog = new Overlay();
            Task<object?> second = host.ShowAsync(dialog);
            Pump.Until(() => first.IsCompleted);
            Assert.True(host.IsDimmed);
            dialog.Cancel();
            Pump.Until(() => second.IsCompleted);
            Assert.False(host.IsDimmed);
            w.Close();
        }
    }
}
