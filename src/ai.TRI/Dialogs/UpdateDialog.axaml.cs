using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Threading;
using Aitri.Updates;

namespace Aitri.Dialogs
{
    /// <summary>
    /// „Nach Updates suchen“ (Befehl app.checkUpdates, Knopf im Infofenster): fragt beim Öffnen nach einer neueren Version (<see cref="UpdateClient"/>;
    /// angeboten wird nur eine mit gültiger Signatur), zeigt ihre Versionshinweise und installiert auf Klick. Installieren lädt das Paket, prüft
    /// es und übergibt an den Hilfsprozess; dabei beendet sich ai.TRI. Fehler stehen im Fenster, daneben der Weg über die Release-Seite.
    /// Esc und „Schließen“ brechen eine laufende Abfrage oder einen Download ab.
    /// </summary>
    public partial class UpdateDialog : Overlay
    {
        readonly CancellationTokenSource _cts = new();
        readonly Func<CancellationToken, Task<UpdateOffer?>>? _check;
        readonly Func<UpdateOffer, IProgress<double>, CancellationToken, Task<string?>>? _install;
        readonly Func<Task>? _openPage;
        UpdateOffer? _offer;
        bool _busy;

        public UpdateDialog()
        {
            InitializeComponent();
            CloseButtonCtl.Click += (_, _) => Close(true);
            InstallButton.Click += async (_, _) => await InstallAsync();
            PageButton.Click += async (_, _) =>
            {
                if (_openPage is { } open) await open();
            };
            Result.ContinueWith(_ => _cts.Cancel(), TaskScheduler.Default);
        }

        /// <param name="check">Abfrage: null = aktuell; <see cref="UpdateException"/> = Meldung im Fenster.</param>
        /// <param name="install">Herunterladen, prüfen, übergeben; null = ai.TRI beendet sich jetzt, sonst die Meldung, warum nicht.</param>
        /// <param name="openPage">Release-Seite im Browser.</param>
        /// <param name="daily">Schalter „Beim Start täglich prüfen“ (<see cref="AppSettings.UpdateCheckDaily"/>).</param>
        /// <param name="setDaily">Speichert den Schalter.</param>
        public UpdateDialog(Func<CancellationToken, Task<UpdateOffer?>> check, Func<UpdateOffer, IProgress<double>, CancellationToken, Task<string?>> install,
            Func<Task> openPage, bool daily, Action<bool> setDaily) : this()
        {
            DailyBox.IsChecked = daily;
            DailyBox.IsCheckedChanged += (_, _) => setDaily(DailyBox.IsChecked == true);
            _check = check;
            _install = install;
            _openPage = openPage;
            AutomationProperties.SetName(this, L.T("Updates"));
            _ = CheckAsync();
        }

        async Task CheckAsync()
        {
            if (_check == null) return;
            Status(L.T("Suche nach Updates …"), error: false);
            _busy = true;
            try
            {
                UpdateOffer? offer = await _check(_cts.Token);
                if (IsClosed) return;
                if (offer == null)
                {
                    Status(L.F("ai.TRI {0} ist aktuell.", AppInfo.Version), error: false);
                    return;
                }
                _offer = offer;
                Status(L.F("Version {0} ist verfügbar (installiert: {1}). Die Signatur des Herausgebers ist geprüft.",
                    UpdateVersion.Format(offer.Version), AppInfo.Version), error: false);
                if (offer.Notes.Length > 0)
                {
                    NotesBlock.Text = offer.Notes;
                    NotesScroll.IsVisible = true;
                }
                Hint(L.T("Beim Installieren beendet sich ai.TRI mit dem Infobereich; laufende Jobs dort werden abgebrochen. Danach startet die " +
                    "neue Fassung. Startet sie nicht, kommt der vorige Stand zurück."));
                InstallButton.IsVisible = true;
                InstallButton.Focus(NavigationMethod.Tab);
            }
            catch (OperationCanceledException)
            {
                // Fenster geschlossen
            }
            catch (UpdateException e)
            {
                Failed(e.Message);
            }
            finally
            {
                _busy = false;
            }
        }

        async Task InstallAsync()
        {
            if (_offer is not { } offer || _install == null || _busy) return;
            _busy = true;
            InstallButton.IsEnabled = false;
            Progress.IsVisible = true;
            Progress.Value = 0;
            Status(L.F("Lade Version {0} …", UpdateVersion.Format(offer.Version)), error: false);
            var progress = new Progress<double>(v => Dispatcher.UIThread.Post(() => Progress.Value = v));
            try
            {
                string? error = await _install(offer, progress, _cts.Token);
                if (IsClosed) return;
                if (error == null)
                {
                    Status(L.T("Update wird installiert. ai.TRI startet gleich neu."), error: false);
                    return;
                }
                Failed(error);
            }
            catch (OperationCanceledException)
            {
                // Fenster geschlossen
            }
            catch (UpdateException e)
            {
                Failed(e.Message);
            }
            finally
            {
                _busy = false;
                if (!IsClosed) Progress.IsVisible = false;
            }
        }

        void Failed(string message)
        {
            Status(message, error: true);
            InstallButton.IsVisible = false;
            PageButton.IsVisible = true;
        }

        void Status(string text, bool error)
        {
            StatusBlock.Text = text;
            StatusBlock.Classes.Set(@"error", error);
        }

        void Hint(string text)
        {
            HintBlock.Text = text;
            HintBlock.IsVisible = true;
        }

        // für Tests
        internal string StatusText => StatusBlock.Text ?? "";
        internal bool CanInstall => InstallButton.IsVisible && InstallButton.IsEnabled;
        internal Avalonia.Controls.Button PageButtonCtl => PageButton;
        internal Avalonia.Controls.Button InstallButtonCtl => InstallButton;
        internal Avalonia.Controls.CheckBox DailyBoxCtl => DailyBox;

        public override void FocusInitial() => CloseButtonCtl.Focus(NavigationMethod.Tab);
    }
}
