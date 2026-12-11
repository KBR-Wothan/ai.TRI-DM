using Aitri.Controls;
using Avalonia.Input;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Rückfrage vor dem Senden an die KI (<see cref="IUiHost.ConfirmKiSendAsync"/>, Grundregeln 3, 5 und 7): nennt die Funktion und – immer –
    /// welche Datenarten an welchen Anbieter gehen (Text aus <see cref="KiService.DescribeSend(KiFeature, KiData)"/>, lokale Anbieter mit „bleibt im eigenen
    /// Rechner bzw. Netz“); ist das Monatslimit erreicht, zusätzlich „Limit erreicht: x USD von y USD – trotzdem senden?“. Das Kästchen
    /// „Für diese Funktion nicht mehr fragen“ fehlt, wenn die Funktion auf „jedes Mal fragen“ steht. Standardknopf und Fokus: Abbrechen (Enter auf Abbrechen oder
    /// dem Kästchen und Esc senden nie); gesendet wird nur mit „Senden“ (Alt+S, Taste auf dem Knopf, Klick). Eingaben in der ersten
    /// Doppelklickzeit nach dem Erscheinen zählen nicht (<see cref="Overlay.PromptInputGuard"/>). Ergebnis: <see cref="KiConsentChoice"/>;
    /// abgebrochen (null) heißt Cancel.
    /// </summary>
    public partial class KiConsentDialog : Overlay
    {
        public KiConsentDialog()
        {
            InitializeComponent();
            InputGuard = PromptInputGuard;   // ein Doppelklick oder eine wiederholte Taste beantwortet nie diese Frage
            SendButton.Click += (_, _) => Close(DontAskBox.IsVisible && DontAskBox.IsChecked == true
                ? KiConsentChoice.SendAndRemember
                : KiConsentChoice.Send);
            CancelButton.Click += (_, _) => Close(KiConsentChoice.Cancel);
        }

        /// <param name="f">Die Funktion, die senden will.</param>
        /// <param name="description">Welche Datenarten an welchen Anbieter gehen (übersetzt).</param>
        /// <param name="limit">Erreichtes Monatslimit; null = nicht erreicht.</param>
        /// <param name="canRemember">Das Kästchen „nicht mehr fragen“ zeigen (nicht bei „jedes Mal fragen“).</param>
        public KiConsentDialog(KiFeature f, string description, KiLimit? limit, bool canRemember) : this()
        {
            FeatureBlock.Text = L.F("Funktion: {0}", KiUi.FeatureName(f));
            MessageBlock.Text = description;
            if (limit != null)
            {
                LimitBlock.Text = L.F("Limit erreicht: {0} USD von {1} USD – trotzdem senden?",
                    limit.SpentUsd.ToString(@"N2", FileColumns.Culture), limit.LimitUsd.ToString(@"N2", FileColumns.Culture));
                LimitBlock.IsVisible = true;
            }
            DontAskBox.IsVisible = canRemember;
        }

        public override void FocusInitial() => CancelButton.Focus(NavigationMethod.Tab);
    }
}
