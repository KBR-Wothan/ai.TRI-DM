using System;
using System.Collections.Generic;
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
    /// <item>Oben steht, was betroffen ist (B3): „1 Element: {Name}“ bzw. „{n} markierte Elemente“, darunter die Namen (bis zu fünf) und die Anzahl samt Größe, nie „0 Ordner“.</item>
    /// <item>Papierkorb: „In den Papierkorb verschieben?“, Standard „In den Papierkorb“ (lässt sich zurückholen);
    /// Kästchen „Nicht mehr fragen“ (<see cref="DontAskAgain"/>).</item>
    /// <item>Endgültig: „Endgültig löschen? Das lässt sich nicht rückgängig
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

        /// <param name="what">
        /// Wahlweise eine eigene Kopfzeile statt „{n} markierte Elemente“ (etwa „alle 12 angezeigten Befunde“ im Prüffenster); die Namen
        /// und die Zählung darunter bleiben.
        /// </param>
        public DeleteDialog(DeleteSummary s, bool permanent, bool noRecycle, string? what = null) : this()
        {
            bool measured = permanent || noRecycle;   // nur dann sind Ordner samt Inhalt gezählt (sonst nur die gewählten Einträge)
            AffectedBlock.Text = Affected(s, measured);
            if (what != null)
            {
                int nl = AffectedBlock.Text.IndexOf('\n', StringComparison.Ordinal);
                AffectedBlock.Text = what + (nl >= 0 ? AffectedBlock.Text[nl..] : "");
            }
            string heading;
            if (measured)
            {
                heading = permanent ? L.T("Endgültig löschen") : L.T("Kein Papierkorb");
                MessageBlock.Text = permanent
                    ? L.T("Endgültig löschen? Das lässt sich nicht rückgängig machen.")
                    : L.T("Diese Einträge können nicht in den Papierkorb (z. B. auf einem Netzlaufwerk). Endgültig löschen? Das lässt sich nicht rückgängig machen. Nein bricht das ganze Löschen ab – dann wird nichts gelöscht, auch nichts in den Papierkorb gelegt.");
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
                MessageBlock.Text = L.T("In den Papierkorb verschieben?");
                DeleteButtonCtl.Content = L.T("In den _Papierkorb");
                DeleteButtonCtl.IsDefault = true;
                DeleteButtonCtl.Classes.Add("accent");   // Hauptknopf (der Papierkorb lässt sich zurückholen)
                CancelButtonCtl.Content = L.T("Abbrechen");
                DontAsk.IsVisible = true;
                _initial = DeleteButtonCtl;
            }
            HeadingText.Text = heading;
            AutomationProperties.SetName(this, heading);
        }

        /// <summary>
        /// Was betroffen ist (B3), nur aus der Auswahl im Speicher: Kopfzeile „1 Element: {Name}“ bzw. „{n} markierte Elemente“, bei mehreren
        /// darunter die Namen (<see cref="Format.Names"/>), dann die Anzahl (<see cref="Format.Counts"/>) mit Größe – nie „0 Dateien“. Lange
        /// Namen erscheinen gekürzt (<see cref="Format.Shorten"/>). Die Größe nur, wenn gezählt wurde oder keine Ordner
        /// dabei sind (ihr Inhalt ist ungezählt).
        /// </summary>
        static string Affected(DeleteSummary s, bool measured)
        {
            int n = s.Names.Count > 0 ? s.Names.Count : s.Files + s.Folders;
            var lines = new List<string> { n == 1 && s.Names.Count == 1 ? L.F("1 Element: {0}", Format.Shorten(s.Names[0])) : L.F("{0} markierte Elemente", n) };
            if (s.Names.Count > 1) lines.Add(Format.Names(s.Names));
            string counts = Format.Counts(s.Files, s.Folders);
            if (counts.Length > 0)
                lines.Add(measured || s.Folders == 0 ? counts + " (" + Format.Size(s.Bytes, FileColumns.Culture) + ")" : counts);
            return string.Join("\n", lines);
        }

        /// <summary>„Nicht mehr fragen“ ist angekreuzt (nur beim Papierkorb).</summary>
        public bool DontAskAgain => DontAsk.IsVisible && DontAsk.IsChecked == true;

        // für Tests
        internal string MessageText => MessageBlock.Text ?? "";
        internal string AffectedText => AffectedBlock.Text ?? "";
        internal CheckBox DontAskBox => DontAsk;
        internal Button DeleteButton => DeleteButtonCtl;
        internal Button CancelButton => CancelButtonCtl;

        public override void FocusInitial() => _initial.Focus(NavigationMethod.Tab);
    }
}
