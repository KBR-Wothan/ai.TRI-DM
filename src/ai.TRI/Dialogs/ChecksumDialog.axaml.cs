using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Prüfsummen erstellen (Konzept 5.3): oben was berechnet wird (Namen, bis zu fünf, und ihr Ordner – aus der Auswahl, ohne Dateizugriff),
    /// darunter die Art (SHA-256 vorgewählt, MD5, SHA-1; Alt+S/M/1) und die Ausgabe (eine gemeinsame Datei im Ordner vorgewählt, oder je Datei
    /// eine daneben; Alt+G/J), dazu, welche Datei(en) entstehen. Enter bzw. „Erstellen“ liefert die geänderte <see cref="ChecksumRequest"/>, Esc
    /// null. Nur Eingaben: gerechnet wird als Auftrag der Warteschlange.
    /// </summary>
    public partial class ChecksumDialog : Overlay
    {
        ChecksumRequest? _proposal;

        public ChecksumDialog()
        {
            InitializeComponent();
            CreateButton.Click += (_, _) => Submit();
            CancelButton.Click += (_, _) => Cancel();
            foreach (RadioButton r in new[] { Sha256Radio, Md5Radio, Sha1Radio, CommonRadio, PerFileRadio })
                r.IsCheckedChanged += (_, _) => ShowTarget();
            // Enter wirkt überall im Dialog (auch auf einem Auswahlknopf), außer auf einem Knopf: dort klickt es ihn
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || e.Source is Button and not Avalonia.Controls.Primitives.ToggleButton) return;
                Submit();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }

        public ChecksumDialog(ChecksumRequest proposal) : this()
        {
            _proposal = proposal;
            string heading = L.T("Prüfsummen erstellen");
            HeadingText.Text = heading;
            AutomationProperties.SetName(this, heading);
            var names = proposal.Sources.Select(FsPath.Name).ToList();
            SourceBlock.Text = names.Count == 0 ? "" : Format.Names(names) + "\n" + L.F("aus {0}", proposal.BaseDir);
            Summary.Text = names.Count == 1 ? L.F("„{0}“ berechnen:", Format.Shorten(names[0])) : L.F("{0} markierte Elemente berechnen:", names.Count);
            Sha256Radio.IsChecked = proposal.Kind == HashKind.Sha256;
            Md5Radio.IsChecked = proposal.Kind == HashKind.Md5;
            Sha1Radio.IsChecked = proposal.Kind == HashKind.Sha1;
            CommonRadio.IsChecked = !proposal.PerFile;
            PerFileRadio.IsChecked = proposal.PerFile;
            ShowTarget();
        }

        // für Tests
        internal HashKind Kind => Md5Radio.IsChecked == true ? HashKind.Md5 : Sha1Radio.IsChecked == true ? HashKind.Sha1 : HashKind.Sha256;
        internal bool PerFile => PerFileRadio.IsChecked == true;
        internal string SourceText => SourceBlock.Text ?? "";
        internal string TargetInfoText => TargetInfo.Text ?? "";
        internal RadioButton Sha256Button => Sha256Radio;

        public override void FocusInitial() => (Md5Radio.IsChecked == true ? Md5Radio : Sha1Radio.IsChecked == true ? Sha1Radio : Sha256Radio).Focus(NavigationMethod.Tab);

        /// <summary>Welche Datei(en) entstehen: der Name der gemeinsamen Datei mit ihrem Ordner, bzw. „neben jeder Datei“ mit der Endung.</summary>
        void ShowTarget()
        {
            if (_proposal == null) return;
            TargetInfo.Text = PerFile
                ? L.F("Neben jeder Datei entsteht eine Datei mit der Endung „{0}“.", ChecksumFormat.Extension(Kind))
                : L.F("Es entsteht „{0}“ in {1}", ChecksumFormat.CommonFileName(_proposal.BaseDir, Kind), _proposal.BaseDir);
        }

        void Submit()
        {
            if (_proposal == null) return;
            Close(_proposal with { Kind = Kind, PerFile = PerFile });
        }
    }
}
