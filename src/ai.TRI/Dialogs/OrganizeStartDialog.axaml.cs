using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Aitri.Dialogs
{
    /// <summary>Was der Nutzer im <see cref="OrganizeStartDialog"/> gewählt hat.</summary>
    public sealed record OrganizeStart(OrganizeBy By, string FreeText, bool AllowRename);

    /// <summary>
    /// Ordner aufräumen, Schritt 1 (Strg+Umschalt+O): „{0} Dateien in „{1}“ ordnen“, wonach geordnet wird (Optionsfelder mit Zugriffstasten;
    /// „Frei beschreiben“ mit Textfeld, nur dort aktiv und dort Pflicht, höchstens <see cref="FolderOrganizer.MaxDescription"/> Zeichen), das
    /// Kästchen „Dateien dürfen umbenannt werden“ (Vorgabe aus) und was gesendet wird. Enter bzw. „Vorschlag holen“ liefert ein
    /// <see cref="OrganizeStart"/>, Esc bzw. „Abbrechen“ null. Sendet und ändert selbst nichts.
    /// </summary>
    public partial class OrganizeStartDialog : Overlay
    {
        public OrganizeStartDialog()
        {
            InitializeComponent();
            OkButton.Click += (_, _) => Accept();
            CancelBtn.Click += (_, _) => Cancel();
            FreeButton.IsCheckedChanged += (_, _) =>
            {
                bool free = FreeButton.IsChecked == true;
                FreeBox.IsEnabled = free;
                if (!free)
                {
                    ErrorBlock.IsVisible = false;
                    return;
                }
                Dispatcher.UIThread.Post(() =>
                {
                    if (FreeBox.IsEnabled) FreeBox.Focus(NavigationMethod.Tab);
                }, DispatcherPriority.Input);
            };
            FreeBox.TextChanged += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(FreeBox.Text)) ErrorBlock.IsVisible = false;
            };
            // Enter überall außer auf einem Knopf (der klickt sich selbst; Optionsfelder und Kästchen zählen nicht): Vorschlag holen
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Handled || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || e.Source is Button and not Avalonia.Controls.Primitives.ToggleButton) return;
                Accept();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }

        /// <param name="files">So viele Dateien werden geordnet.</param>
        /// <param name="folderName">Name des Ordners (schon bereinigt, nie ein Pfad).</param>
        public OrganizeStartDialog(int files, string folderName) : this()
        {
            string heading = L.F("{0} Dateien in „{1}“ ordnen", files, folderName);
            HeadingText.Text = heading;
            AutomationProperties.SetName(this, heading);
        }

        // für Tests
        internal string Heading => HeadingText.Text ?? "";
        internal RadioButton KindRadio => KindButton;
        internal RadioButton FreeRadio => FreeButton;
        internal TextBox FreeInput => FreeBox;
        internal CheckBox RenameBox => RenameCheck;
        internal Button FetchButton => OkButton;
        internal string SentNote => SentBlock.Text ?? "";
        internal string ErrorText => ErrorBlock.IsVisible ? ErrorBlock.Text ?? "" : "";

        public override void FocusInitial() => KindButton.Focus(NavigationMethod.Tab);

        void Accept()
        {
            OrganizeBy by = FreeButton.IsChecked == true ? OrganizeBy.Free
                : YearButton.IsChecked == true ? OrganizeBy.Year
                : KindYearButton.IsChecked == true ? OrganizeBy.KindAndYear
                : OrganizeBy.Kind;
            string text = (FreeBox.Text ?? "").Trim();
            if (by == OrganizeBy.Free && text.Length == 0)
            {
                ErrorBlock.Text = L.T("Bitte beschreiben, wonach geordnet werden soll.");
                ErrorBlock.IsVisible = true;
                FreeBox.Focus(NavigationMethod.Tab);
                return;
            }
            Close(new OrganizeStart(by, by == OrganizeBy.Free ? text : "", RenameCheck.IsChecked == true));
        }
    }
}
