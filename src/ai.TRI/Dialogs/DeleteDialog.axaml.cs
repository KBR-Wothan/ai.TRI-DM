using Aitri.Controls;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Rückfrage vor dem Löschen (<see cref="IUiHost.ConfirmDeleteAsync"/>); liefert true = löschen.
    /// <list type="bullet">
    /// <item>Papierkorb: „1 Element / {n} Elemente in den Papierkorb verschieben?“, Standard „In den Papierkorb“ (lässt sich zurückholen);
    /// Kästchen „Nicht mehr fragen“ (<see cref="DontAskAgain"/>).</item>
    /// <item>Endgültig: „{1 Datei | n Dateien} und {1 Ordner | n Ordner} ({Größe}) endgültig löschen? Das lässt sich nicht rückgängig
    /// machen.“ – Standard und Fokus auf <b>Abbrechen</b>: Enter (mit jeder Umschalttaste) löscht nie, gelöscht wird nur mit „Endgültig
    /// löschen“ (Leertaste auf dem Knopf, Alt+E, Klick).</item>
    /// <item>Ohne Papierkorb (z. B. Netzlaufwerk): dieselbe Zählung, endgültig löschen ja/nein – Standard und Fokus auf <b>Nein</b>; Nein
    /// bricht das ganze Löschen ab, auch für Einträge, die in den Papierkorb könnten (Ruling R18).</item>
    /// </list>
    /// Einzahl und Mehrzahl sind eigene Texte (Ruling R27). Eingaben in der ersten Doppelklickzeit (mindestens 300 ms) nach dem
    /// Erscheinen zählen nicht (<see cref="Overlay.PromptInputGuard"/>).
    /// </summary>
    public partial class DeleteDialog : Overlay
    {
        Button _initial;
        bool _destructive;   // endgültig oder ohne Papierkorb

        public DeleteDialog()
        {
            InitializeComponent();
            InputGuard = PromptInputGuard;   // Doppelklick/wiederholte Taste trifft nie die nächste Frage
            _initial = CancelButtonCtl;
            DeleteButtonCtl.Click += (_, _) => Close(true);
            CancelButtonCtl.Click += (_, _) => Close(false);
            // endgültig: Enter löscht nie – mit keiner Umschalttaste und auch nicht, wenn der Löschknopf den Fokus hat (dann Leertaste,
            // Alt+E oder Klick); ein Knopf reagiert in Avalonia auf Enter ungeachtet von Umschalt/Strg/Alt
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (!_destructive || e.Handled || e.Key != Key.Enter) return;
                Close(false);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }

        public DeleteDialog(DeleteSummary s, bool permanent, bool noRecycle) : this()
        {
            string size = Format.Size(s.Bytes, FileColumns.Culture);
            string files = Files(s.Files), folders = Folders(s.Folders);
            string heading;
            if (permanent || noRecycle)
            {
                heading = permanent ? L.T("Endgültig löschen") : L.T("Kein Papierkorb");
                MessageBlock.Text = permanent
                    ? L.F("{0} und {1} ({2}) endgültig löschen? Das lässt sich nicht rückgängig machen.", files, folders, size)
                    : L.F("{0} und {1} ({2}) können nicht in den Papierkorb (z. B. auf einem Netzlaufwerk). Endgültig löschen? Das lässt sich nicht rückgängig machen. Nein bricht das ganze Löschen ab – dann wird nichts gelöscht, auch nichts in den Papierkorb gelegt.", files, folders, size);
                DeleteButtonCtl.Content = permanent ? L.T("_Endgültig löschen") : L.T("_Ja, endgültig löschen");
                DeleteButtonCtl.Classes.Add("danger");
                CancelButtonCtl.Content = permanent ? L.T("Abbrechen") : L.T("_Nein");
                CancelButtonCtl.IsDefault = true;
                _initial = CancelButtonCtl;
                _destructive = true;
            }
            else
            {
                heading = L.T("In den Papierkorb");
                int n = s.Files + s.Folders;
                MessageBlock.Text = n == 1 ? L.T("1 Element in den Papierkorb verschieben?") : L.F("{0} Elemente in den Papierkorb verschieben?", n);
                DeleteButtonCtl.Content = L.T("In den _Papierkorb");
                DeleteButtonCtl.IsDefault = true;
                CancelButtonCtl.Content = L.T("Abbrechen");
                DontAsk.IsVisible = true;
                _initial = DeleteButtonCtl;
            }
            HeadingText.Text = heading;
            AutomationProperties.SetName(this, heading);
        }

        /// <summary>„1 Datei“ / „{n} Dateien“ – Einzahl und Mehrzahl als eigene Texte (Ruling R27).</summary>
        static string Files(int n) => n == 1 ? L.T("1 Datei") : L.F("{0} Dateien", n);

        /// <summary>„1 Ordner“ / „{n} Ordner“ (im Deutschen gleich, im Englischen nicht).</summary>
        static string Folders(int n) => n == 1 ? L.T("1 Ordner") : L.F("{0} Ordner", n);

        /// <summary>„Nicht mehr fragen“ ist angekreuzt (nur beim Papierkorb).</summary>
        public bool DontAskAgain => DontAsk.IsVisible && DontAsk.IsChecked == true;

        // für Tests
        internal string MessageText => MessageBlock.Text ?? "";
        internal CheckBox DontAskBox => DontAsk;
        internal Button DeleteButton => DeleteButtonCtl;
        internal Button CancelButton => CancelButtonCtl;

        public override void FocusInitial() => _initial.Focus(NavigationMethod.Tab);
    }
}
