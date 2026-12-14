using System.Linq;
using Aitri.Views;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Entpacken (Alt+F9, F5 im zip-Tab; Konzept 5.1): oben was entpackt wird (die Archive bzw. die Zahl der Einträge und ihr Archiv), darunter der
    /// Zielordner – vorbelegt mit dem Vorschlag (anderes Panel), bearbeitbar, relativ vom Vorschlag aus – und die Wahl „direkt hinein“ / „in
    /// Unterordner {Archivname}“ (Alt+D/U; Vorgabe aus dem Vorschlag). Enter bzw. „Entpacken“ liefert die geänderte
    /// <see cref="UnpackRequest"/>, Esc null. Nur Eingaben: entpackt wird als Auftrag der Warteschlange.
    /// </summary>
    public partial class UnpackDialog : Overlay
    {
        UnpackRequest? _proposal;

        public UnpackDialog()
        {
            InitializeComponent();
            UnpackButton.Click += (_, _) => Submit();
            CancelButton.Click += (_, _) => Cancel();
            Target.TextChanged += (_, _) => TargetError.IsVisible = false;
            // Enter im Feld: entpacken – nicht erst über den Standardknopf des Fensters
            Target.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                Submit();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }

        /// <param name="fs">Nur für den Namen des Unterordners (reine Textprüfung der Namen, kein Zugriff).</param>
        public UnpackDialog(UnpackRequest proposal, IFileSystem fs) : this()
        {
            _proposal = proposal;
            string heading = L.T("Entpacken");
            HeadingText.Text = heading;
            AutomationProperties.SetName(this, heading);
            var archives = proposal.Sources.Select(s => FsPath.Name(s.DisplayName)).ToList();
            if (proposal.Sources.Count == 1 && proposal.Sources[0].Indexes is { } chosen)
            {
                // aus einem zip-Tab: die gewählten Einträge eines Archivs
                SourceBlock.Text = L.F("aus {0}", proposal.Sources[0].DisplayName);
                Summary.Text = chosen.Count == 1 ? L.T("1 Eintrag entpacken nach:") : L.F("{0} Einträge entpacken nach:", chosen.Count);
            }
            else
            {
                SourceBlock.Text = Format.Names(archives);
                Summary.Text = archives.Count == 1 ? L.F("„{0}“ entpacken nach:", Format.Shorten(archives[0])) : L.F("{0} Archive entpacken nach:", archives.Count);
            }
            SubfolderRadio.Content = archives.Count == 1
                ? L.F("in _Unterordner „{0}“", ZipExtractJob.SubfolderName(proposal.Sources[0].DisplayName, fs))
                : L.T("in je einen _Unterordner mit dem Namen des Archivs");
            Target.Text = proposal.TargetDir;
            Target.CaretIndex = proposal.TargetDir.Length;
            DirectRadio.IsChecked = !proposal.IntoSubfolder;
            SubfolderRadio.IsChecked = proposal.IntoSubfolder;
        }

        // für Tests
        internal TextBox TargetBox => Target;
        internal string SummaryText => Summary.Text ?? "";
        internal string SourceText => SourceBlock.Text ?? "";
        internal string SubfolderText => SubfolderRadio.Content as string ?? "";
        internal bool IntoSubfolder => SubfolderRadio.IsChecked == true;
        internal string TargetErrorText => TargetError.IsVisible ? TargetError.Text ?? "" : "";

        public override void FocusInitial()
        {
            Target.Focus(NavigationMethod.Tab);
            Target.SelectAll();
        }

        void Submit()
        {
            if (_proposal == null) return;
            string? target = PathBar.Resolve(Target.Text ?? "", _proposal.TargetDir);
            if (target == null || !FsPath.IsFullyQualified(target))
            {
                ShowError(L.T("Bitte einen Zielordner angeben."));
                return;
            }
            Close(_proposal with { TargetDir = target, IntoSubfolder = IntoSubfolder });
        }

        void ShowError(string message)
        {
            TargetError.Text = message;
            TargetError.IsVisible = true;
            Target.Focus(NavigationMethod.Tab);
        }
    }
}
