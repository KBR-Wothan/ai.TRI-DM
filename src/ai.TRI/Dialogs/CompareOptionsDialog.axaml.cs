using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Optionen des Ordnervergleichs (Umschalt+F2 / Cmd+Umschalt+K, Konzept 5.5): Unterordner einbeziehen, Verschobene erkennen, Inhalt
    /// vergleichen, „1 Stunde Versatz ignorieren“, Ausschlüsse (Namensmuster durch „;“ getrennt); die Zeittoleranz von 2 s steht als Text da
    /// (fest). Vorbelegt mit den gemerkten Einstellungen; Enter vergleicht, Esc bricht ab, jedes Feld hat eine Zugriffstaste.
    /// Ergebnis: die <see cref="CompareOptions"/>.
    /// </summary>
    public partial class CompareOptionsDialog : Overlay
    {
        public CompareOptionsDialog()
        {
            InitializeComponent();
            ExcludesLabel.Target = ExcludesInput;
            ToleranceBlock.Text = L.F("Zeittoleranz: {0} s (fest) – kleinere Zeitabstände gelten als gleich.",
                (int)CompareOptions.Tolerance.TotalSeconds);
            CompareButton.Click += (_, _) => Close(Chosen());
            CancelButton.Click += (_, _) => Cancel();
            AutomationProperties.SetName(this, L.T("Ordner vergleichen"));
        }

        public CompareOptionsDialog(CompareSettings s) : this()
        {
            ArgumentNullException.ThrowIfNull(s);
            RecursiveInput.IsChecked = s.Recursive;
            MovedInput.IsChecked = s.DetectMoved;
            ContentInput.IsChecked = s.Content;
            HourInput.IsChecked = s.IgnoreHourOffset;
            ExcludesInput.Text = string.Join(@"; ", s.Excludes ?? []);
        }

        // für Tests
        internal CheckBox RecursiveBox => RecursiveInput;
        internal CheckBox MovedBox => MovedInput;
        internal CheckBox ContentBox => ContentInput;
        internal CheckBox HourBox => HourInput;
        internal TextBox ExcludesBox => ExcludesInput;
        internal string ToleranceText => ToleranceBlock.Text ?? "";

        public override void FocusInitial() => RecursiveInput.Focus(NavigationMethod.Tab);

        /// <summary>Die gewählten Optionen; Ausschlüsse ohne leere Einträge und Leerzeichen am Rand.</summary>
        CompareOptions Chosen() => new(RecursiveInput.IsChecked == true, MovedInput.IsChecked == true, ContentInput.IsChecked == true,
            HourInput.IsChecked == true, Excludes(ExcludesInput.Text));

        internal static string[] Excludes(string? text)
            => (text ?? "").Split(';').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
    }
}
