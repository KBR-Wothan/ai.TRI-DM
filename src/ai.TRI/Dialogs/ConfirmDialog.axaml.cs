using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Ja/Nein-Rückfrage über einem Fenster. Enter wählt den Standardknopf, Esc (oder Schließen des Fensters) heißt Nein;
    /// Zugriffstasten über "_" im Knopftext.
    /// </summary>
    public partial class ConfirmDialog : Window
    {
        Button? _initialFocus;

        public ConfirmDialog()
        {
            InitializeComponent();
            Title = AppInfo.Name;
        }

        /// <summary>Der angezeigte Fragetext.</summary>
        public string Message => MessageText.Text ?? "";

        /// <summary>True = <paramref name="yes"/> gewählt. <paramref name="yesIsDefault"/>: welcher Knopf auf Enter reagiert und den Fokus bekommt.</summary>
        public static Task<bool> AskAsync(Window owner, string message, string yes, string no, bool yesIsDefault)
            => Create(message, yes, no, yesIsDefault).ShowDialog<bool>(owner);

        /// <summary>Der Dialog, noch nicht gezeigt. Ist „Ja“ der Standardknopf, ist er der Hauptknopf (Akzentfarbe); ein Standardknopf „Nein“ bleibt neutral.</summary>
        internal static ConfirmDialog Create(string message, string yes, string no, bool yesIsDefault)
        {
            var d = new ConfirmDialog();
            d.MessageText.Text = message;
            d.YesButton.Content = yes;
            d.NoButton.Content = no;
            d.YesButton.IsDefault = yesIsDefault;
            d.NoButton.IsDefault = !yesIsDefault;
            if (yesIsDefault) d.YesButton.Classes.Add("accent");
            d._initialFocus = yesIsDefault ? d.YesButton : d.NoButton;
            return d;
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            _initialFocus?.Focus(NavigationMethod.Tab);   // wie per Tastatur: der Fokus ist sichtbar
        }

        void OnYes(object? sender, RoutedEventArgs e) => Close(true);

        void OnNo(object? sender, RoutedEventArgs e) => Close(false);
    }
}
