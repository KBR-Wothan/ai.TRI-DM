using System.Linq;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Packen (Alt+F5, Konzept 5.1): oben was gepackt wird (Namen, bis zu fünf, und ihr Ordner – aus der Auswahl, ohne Dateizugriff), darunter das
    /// neue zip – vorbelegt mit dem Vorschlag, bearbeitbar; ein relativer Pfad gilt vom Ordner des Vorschlags aus (dem anderen Panel) – und die
    /// Komprimierung (Normal, Schnell, Ohne; Alt+N/S/O). Enter bzw. „Packen“ liefert die geänderte <see cref="PackRequest"/>, Esc null. Nur
    /// Eingaben: gepackt wird als Auftrag der Warteschlange.
    /// </summary>
    public partial class PackDialog : Overlay
    {
        PackRequest? _proposal;

        public PackDialog()
        {
            InitializeComponent();
            PackButton.Click += (_, _) => Submit();
            CancelButton.Click += (_, _) => Cancel();
            Target.TextChanged += (_, _) => TargetError.IsVisible = false;
            // Enter im Feld: packen – nicht erst über den Standardknopf des Fensters
            Target.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                Submit();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }

        public PackDialog(PackRequest proposal) : this()
        {
            _proposal = proposal;
            string heading = L.T("Packen");
            HeadingText.Text = heading;
            AutomationProperties.SetName(this, heading);
            var names = proposal.Sources.Select(FsPath.Name).ToList();
            SourceBlock.Text = names.Count == 0 ? "" : Format.Names(names) + "\n" + L.F("aus {0}", proposal.BaseDir);
            Summary.Text = names.Count == 1 ? L.F("„{0}“ packen nach:", Format.Shorten(names[0])) : L.F("{0} markierte Elemente packen nach:", names.Count);
            Target.Text = proposal.TargetZip;
            Target.CaretIndex = proposal.TargetZip.Length;
            NormalRadio.IsChecked = proposal.Compression == ZipCompression.Normal;
            FastRadio.IsChecked = proposal.Compression == ZipCompression.Fast;
            NoneRadio.IsChecked = proposal.Compression == ZipCompression.None;
        }

        // für Tests
        internal TextBox TargetBox => Target;
        internal string SummaryText => Summary.Text ?? "";
        internal string SourceText => SourceBlock.Text ?? "";
        internal string TargetErrorText => TargetError.IsVisible ? TargetError.Text ?? "" : "";
        internal ZipCompression Compression
            => FastRadio.IsChecked == true ? ZipCompression.Fast : NoneRadio.IsChecked == true ? ZipCompression.None : ZipCompression.Normal;

        public override void FocusInitial()
        {
            Target.Focus(NavigationMethod.Tab);
            // nur den Namen ohne „.zip“ markieren: gleich überschreibbar, Ordner und Endung bleiben
            string text = Target.Text ?? "";
            int start = text.Length - FsPath.Name(text).Length;
            int end = text.EndsWith(@".zip", System.StringComparison.OrdinalIgnoreCase) ? text.Length - 4 : text.Length;
            Target.SelectionStart = start;
            Target.SelectionEnd = end;
        }

        void Submit()
        {
            if (_proposal == null) return;
            string? baseDir = FsPath.Parent(_proposal.TargetZip);
            string? target = PathBar.Resolve(Target.Text ?? "", baseDir ?? "");
            if (target == null || !FsPath.IsFullyQualified(target) || FsPath.Parent(target) == null || FsPath.Name(target).Length == 0
                || Target.Text?.TrimEnd().EndsWith(FsPath.Separator) == true)
            {
                ShowError(L.T("Bitte einen Dateinamen für das Archiv angeben."));
                return;
            }
            Close(_proposal with { TargetZip = target, Compression = Compression });
        }

        void ShowError(string message)
        {
            TargetError.Text = message;
            TargetError.IsVisible = true;
            Target.Focus(NavigationMethod.Tab);
        }
    }
}
