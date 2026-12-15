using System;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Updates;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Updatefenster: zeigt das Ergebnis der Abfrage (aktuell, Angebot mit Versionshinweisen, Fehler), bietet „Installieren“ nur bei einem
    /// Angebot und bei Fehlern die Release-Seite; der Schalter „täglich prüfen“ wird sofort übernommen; Schließen bricht die Abfrage ab.
    /// </summary>
    public sealed class UpdateDialogTests
    {
        static UpdateOffer Offer()
        {
            // nur für die Anzeige: ein gültig aufgebautes Manifest (die Signatur prüft hier niemand)
            byte[] m = System.Text.Encoding.UTF8.GetBytes("{\"product\":\"ai.TRI\",\"rid\":\"win-x64\",\"version\":\"9.0.0\",\"file\":\"ai.TRI-9.0.0-win-x64.zip\","
                + "\"size\":10,\"sha256\":\"" + new string('a', 64) + "\"}");
            return new UpdateOffer(new Version(9, 0, 0), "Neu: alles", m, [], UpdateManifest.Parse(m),
                new Uri("https://github.com/KBR-Wothan/ai.TRI-DM/releases/download/v9.0.0/ai.TRI-9.0.0-win-x64.zip"));
        }

        [AvaloniaFact]
        public void UpToDate_NoInstall()
        {
            var d = new UpdateDialog(_ => Task.FromResult<UpdateOffer?>(null), (_, _, _) => Task.FromResult<string?>(null), () => Task.CompletedTask,
                true, _ => { });
            Pump.Until(() => d.StatusText.Contains(AppInfo.Version));
            Assert.False(d.CanInstall);
        }

        [AvaloniaFact]
        public void Offer_Install_ErrorShowsReleasePage()
        {
            int installs = 0;
            var d = new UpdateDialog(_ => Task.FromResult<UpdateOffer?>(Offer()), (_, _, _) =>
            {
                installs++;
                return Task.FromResult<string?>("geht nicht");
            }, () => Task.CompletedTask, true, _ => { });
            Pump.Until(() => d.CanInstall);
            Assert.Contains("9.0.0", d.StatusText);
            d.InstallButtonCtl.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Pump.Until(() => d.StatusText == "geht nicht");
            Assert.Equal(1, installs);
            Assert.False(d.CanInstall);
            Assert.True(d.PageButtonCtl.IsVisible);
        }

        [AvaloniaFact]
        public void CheckFails_MessageAndReleasePage()
        {
            var d = new UpdateDialog(_ => Task.FromException<UpdateOffer?>(new UpdateException("Signatur ungültig")),
                (_, _, _) => Task.FromResult<string?>(null), () => Task.CompletedTask, false, _ => { });
            Pump.Until(() => d.StatusText == "Signatur ungültig");
            Assert.True(d.PageButtonCtl.IsVisible);
            Assert.False(d.CanInstall);
        }

        [AvaloniaFact]
        public void DailySwitch_AppliedImmediately()
        {
            bool? daily = null;
            var d = new UpdateDialog(_ => Task.FromResult<UpdateOffer?>(null), (_, _, _) => Task.FromResult<string?>(null), () => Task.CompletedTask,
                true, on => daily = on);
            Assert.True(d.DailyBoxCtl.IsChecked);
            d.DailyBoxCtl.IsChecked = false;
            Assert.False(daily);
        }

        [AvaloniaFact]
        public void Close_CancelsCheck()
        {
            CancellationToken seen = default;
            var pending = new TaskCompletionSource<UpdateOffer?>();
            var d = new UpdateDialog(ct =>
            {
                seen = ct;
                return pending.Task.WaitAsync(ct);
            }, (_, _, _) => Task.FromResult<string?>(null), () => Task.CompletedTask, true, _ => { });
            d.Cancel();
            Pump.Until(() => seen.IsCancellationRequested);
        }
    }
}
