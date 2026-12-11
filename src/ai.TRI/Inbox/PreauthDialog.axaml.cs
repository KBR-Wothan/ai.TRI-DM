using System;
using System.IO;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia.Controls;
using Avalonia.Input;

namespace Aitri.Inbox
{
    /// <summary>
    /// Vorautorisierung eines Jobs (Konzept 5.8, Hauptkonzept 5.7a Regel 8): erscheint, wenn im Job-Fenster Zeitplan, „Beim Öffnen prüfen“ oder
    /// automatisches Ablegen eingeschaltet werden oder eine Änderung bei eingeschalteten Schaltern mehr verlangt als bestätigt, und – nur
    /// Senden – beim ersten „Jetzt abarbeiten“ ohne Zustimmung. Zeigt, was gesendet wird (<see cref="KiService.DescribeSend(KiFeature, KiData, KiRoute?)"/>
    /// und darunter <see cref="InboxPrivacy"/>), ob der Job ohne Fenster läuft und bei Automatik, was ohne Rückfrage geändert wird. „Bestätigen“
    /// erst mit dem Pflicht-Kästchen „Ich erlaube das für diesen Job“; Standardknopf und Fokus: Abbrechen; Eingaben gleich nach dem Erscheinen
    /// zählen nicht (<see cref="Overlay.PromptInputGuard"/>). Ergebnis: true = bestätigt, null = abgebrochen.
    /// </summary>
    public partial class PreauthDialog : Overlay
    {
        public PreauthDialog()
        {
            InitializeComponent();
            InputGuard = PromptInputGuard;   // ein Doppelklick oder eine wiederholte Taste erteilt nie die Erlaubnis
            AllowBox.IsCheckedChanged += (_, _) => ConfirmButton.IsEnabled = AllowBox.IsChecked == true;
            ConfirmButton.Click += (_, _) =>
            {
                if (AllowBox.IsChecked == true) Close(true);
            };
            CancelButton.Click += (_, _) => Cancel();
        }

        /// <param name="sendText">Was an welchen Anbieter gesendet wird (<see cref="KiService.DescribeSend(KiFeature, KiData, KiRoute?)"/>).</param>
        /// <param name="details">Der Text „Was gesendet wird“ des Belegeingangs (<see cref="InboxPrivacy.Describe(KiProviderConfig, int, bool)"/>).</param>
        /// <param name="scheduled">Der Job läuft ohne Fenster (Zeitplan, Beim Öffnen prüfen).</param>
        /// <param name="autoChanges">Der Job legt sicher erkannte Belege ohne Rückfrage ab.</param>
        public PreauthDialog(string sendText, string details, bool scheduled, bool autoChanges) : this()
        {
            bool sendOnly = !scheduled && !autoChanges;
            Heading.Text = sendOnly ? L.T("Daten dieses Jobs an die KI senden?") : L.T("Erlaubnis für diesen Job");
            Avalonia.Automation.AutomationProperties.SetName(this, Heading.Text);
            SendBlock.Text = sendText;
            DetailBlock.Text = details;
            DetailBlock.IsVisible = details.Length > 0;
            ScheduledBlock.IsVisible = scheduled;
            AutoBlock.IsVisible = autoChanges;
        }

        public override void FocusInitial() => CancelButton.Focus(NavigationMethod.Tab);

        /// <summary>
        /// Fragt die Vorautorisierung für das, was <paramref name="job"/> mit den geltenden KI-Einstellungen braucht (<see cref="JobDefinition.Needs"/>;
        /// ohne Zeitplan und Automatik nur das Senden), über <paramref name="owner"/>. Bestätigt: speichert die Zustimmung des Jobs im Tor
        /// (<see cref="KiGate.Confirm"/> im Hintergrund, Kennung <c>job.Id.ToString("N")</c>) und liefert die Vorautorisierung mit Zeitpunkt –
        /// gesetzt und gespeichert wird sie vom Aufrufer, erst jetzt. Abgebrochen, ohne Anbieter oder Zustimmung nicht gespeichert
        /// (<paramref name="failed"/> bekommt die übersetzte Meldung): null. Vom UI-Thread.
        /// </summary>
        public static async Task<JobPreauth?> AskAsync(Window owner, InboxJob job, KiService ki, Action<string> failed)
        {
            ArgumentNullException.ThrowIfNull(owner);
            ArgumentNullException.ThrowIfNull(job);
            ArgumentNullException.ThrowIfNull(ki);
            KiSettings s = ki.Settings;
            JobPreauth needs = job.Needs(s);
            if (needs.ProviderId.Length == 0)
            {
                failed(L.T("Für diesen Job ist kein KI-Anbieter eingerichtet."));
                return null;
            }
            string send = ki.DescribeSend(KiFeature.Inbox, needs.Sends, job.Route);
            KiProviderConfig? provider = s.Providers?.Find(p => p != null && string.Equals(p.Id, needs.ProviderId, StringComparison.Ordinal));
            string details = provider == null ? "" : InboxPrivacy.Describe(provider, (job.Naming ?? new NamingProfile()).MaxPages, job.SendPageImages);
            if (await OverlayWindow.ShowAsync(owner, new PreauthDialog(send, details, needs.Scheduled, needs.AutoChanges)) is not true) return null;
            DateTime now = DateTime.UtcNow;
            var consent = new KiConsent(KiFeature.Inbox, needs.ProviderId, needs.Sends, now, job.Id.ToString(@"N"));
            try
            {
                await Task.Run(() => ki.Gate.Confirm(consent));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed(L.F("Die Erlaubnis ließ sich nicht speichern: {0}", e.Message));
                return null;
            }
            needs.ConfirmedUtc = now;
            return needs;
        }
    }
}
