using System;
using System.Globalization;
using Aitri.Controls;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Konflikt eines Auftrags (das Ziel gibt es schon): Titel „{Auftrag}: Konflikt“, Quelle und Ziel mit Größe und Datum, die neuere Seite
    /// hervorgehoben. Überschreiben (Alt+B), Überspringen (Alt+S, Standard), Umbenennen (Alt+U; Name im Feld daneben, leer = freier Name
    /// „Name (2)“), Nur wenn neuer (Alt+N); „für alle weiteren dieses Auftrags“ (Alt+A). Bei <see cref="ConflictInfo.SameFile"/> nur
    /// Überspringen und Umbenennen. Liefert eine <see cref="ConflictAnswer"/>; Esc schließt ohne Antwort (der Auftrag wartet weiter).
    /// </summary>
    public partial class ConflictDialog : Overlay
    {
        /// <summary>Unterschiede bis hierhin gelten als gleich alt (Dateisysteme speichern Zeiten verschieden genau).</summary>
        static readonly TimeSpan SameAge = TimeSpan.FromSeconds(2);

        Func<string, string?> _validate = _ => null;

        public ConflictDialog()
        {
            InitializeComponent();
            InputGuard = PromptInputGuard;   // Doppelklick/wiederholte Taste trifft nie die nächste Frage
            Job = null!;
            OverwriteButtonCtl.Click += (_, _) => Answer(ConflictChoice.Overwrite);
            SkipButtonCtl.Click += (_, _) => Answer(ConflictChoice.Skip);
            NewerButtonCtl.Click += (_, _) => Answer(ConflictChoice.OverwriteIfNewer);
            RenameButtonCtl.Click += (_, _) => Rename();
            ForAll.IsCheckedChanged += (_, _) => NewName.IsEnabled = ForAll.IsChecked != true;
            NewName.PlaceholderText = L.T("leer lassen: freier Name wie „Name (2)“");
            NewName.TextChanged += (_, _) => ShowNameError(Validate(NewName.Text));
            // Eingabe im Namensfeld heißt Umbenennen, nicht der Standardknopf
            NewName.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                Rename();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }

        public ConflictDialog(Job job, ConflictInfo c, Func<string, string?> validate) : this()
        {
            Job = job;
            _validate = validate;
            string heading = L.F("{0}: Konflikt", job.Title);
            HeadingText.Text = heading;
            AutomationProperties.SetName(this, heading);
            QuestionText.Text = c.SameFile
                ? L.T("Quelle und Ziel sind dieselbe Datei – überschreiben geht nicht, nur überspringen oder unter neuem Namen kopieren.")
                : L.F("„{0}“ gibt es am Ziel schon.", FsPath.Name(c.TargetPath));
            CultureInfo culture = FileColumns.Culture;
            Fill(SourcePath, SourceSize, SourceDate, c.SourcePath, c.Source, culture);
            Fill(TargetPath, TargetSize, TargetDate, c.TargetPath, c.Target, culture);
            TimeSpan diff = c.Source.ModifiedUtc - c.Target.ModifiedUtc;
            bool sourceNewer = !c.SameFile && diff > SameAge, targetNewer = !c.SameFile && -diff > SameAge;
            Highlight(sourceNewer, SourcePath, SourceSize, SourceDate, SourceNewer);
            Highlight(targetNewer, TargetPath, TargetSize, TargetDate, TargetNewer);
            OverwriteButtonCtl.IsVisible = !c.SameFile;
            NewerButtonCtl.IsVisible = !c.SameFile;
            Warning.IsVisible = !c.SameFile;
        }

        /// <summary>Der Auftrag, der fragt.</summary>
        internal Job Job { get; }

        // für Tests
        internal string Heading => HeadingText.Text ?? "";
        internal string WarningText => Warning.IsVisible ? Warning.Text ?? "" : "";
        internal Button OverwriteButton => OverwriteButtonCtl;
        internal Button SkipButton => SkipButtonCtl;
        internal Button RenameButton => RenameButtonCtl;
        internal Button NewerButton => NewerButtonCtl;
        internal CheckBox ForAllBox => ForAll;
        internal TextBox NameBox => NewName;

        public override void FocusInitial() => SkipButtonCtl.Focus(NavigationMethod.Tab);

        static void Fill(TextBlock path, TextBlock size, TextBlock date, string fullPath, FileEntry e, CultureInfo culture)
        {
            path.Text = fullPath;
            ToolTip.SetTip(path, fullPath);
            size.Text = e.IsDir ? L.T("Ordner") : Format.Size(e.Size, culture);
            date.Text = Format.Date(e.ModifiedUtc, culture);
        }

        static void Highlight(bool newer, TextBlock path, TextBlock size, TextBlock date, TextBlock badge)
        {
            foreach (TextBlock t in new[] { path, size, date }) t.Classes.Set("newer", newer);
            badge.IsVisible = newer;
        }

        void Answer(ConflictChoice choice) => Close(new ConflictAnswer(choice, ForAll.IsChecked == true));

        void Rename()
        {
            bool forAll = ForAll.IsChecked == true;
            string name = forAll ? "" : NewName.Text ?? "";
            string? error = Validate(name);
            if (error != null)
            {
                ShowNameError(error);
                NewName.Focus(NavigationMethod.Tab);
                return;
            }
            Close(new ConflictAnswer(ConflictChoice.Rename, forAll, name.Length == 0 ? null : name));
        }

        /// <summary>Leerer Name ist gültig (= freien Namen vorschlagen lassen); sonst die Regeln des Dateisystems.</summary>
        string? Validate(string? name) => string.IsNullOrEmpty(name) ? null : _validate(name);

        void ShowNameError(string? error)
        {
            NameError.Text = error;
            NameError.IsVisible = error != null;
            NewName.Classes.Set("invalid", error != null);
        }
    }
}
