using System.Collections.Generic;
using System.Linq;
using Aitri.Controls;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Vorschau des Angleichens (<see cref="IUiHost.ConfirmSyncAsync"/>, Konzept 5.6); liefert true = ausführen.
    /// <list type="bullet">
    /// <item>Zähler „Kopieren → {0} · Kopieren ← {1} · Verschieben {2} · Löschen {3} · Überschreiben {4} · {Datenmenge}“.</item>
    /// <item>Die Liste der Aktionen (ohne „nichts tun“); Überschreiben und Löschen in der Warnfarbe, auf Seiten ohne Papierkorb mit
    /// „endgültig (kein Papierkorb)“. Die Liste ist per Tastatur erreichbar (Tab, Pfeiltasten).</item>
    /// <item>Ziele ohne Papierkorb: „{0} Aktionen lassen sich nicht rückgängig machen (kein Papierkorb)“ (F17: dann auch nicht das Ganze in einem
    /// Schritt) und das Pflicht-Kästchen „Ich habe verstanden“ (Leertaste, Alt+I); „Angleichen“ geht erst danach.</item>
    /// <item>Wird gelöscht, überschrieben oder ist etwas nicht rückgängig zu machen: Standard und Fokus auf <b>Abbrechen</b>, Enter führt nie aus
    /// (dann Alt+A, Leertaste auf dem Knopf oder Klick); sonst ist „Angleichen“ der Standardknopf. Esc bricht ab.</item>
    /// </list>
    /// Eingaben in der ersten Doppelklickzeit zählen nicht (<see cref="Overlay.PromptInputGuard"/>).
    /// </summary>
    public partial class SyncPreviewDialog : Overlay
    {
        const string DangerClass = @"danger";

        Button _initial;
        bool _destructive, _needsConsent;

        public SyncPreviewDialog()
        {
            InitializeComponent();
            InputGuard = PromptInputGuard;
            _initial = CancelButtonCtl;
            RunButtonCtl.Click += (_, _) =>
            {
                if (CanRun) Close(true);
            };
            CancelButtonCtl.Click += (_, _) => Close(false);
            UnderstoodBox.IsCheckedChanged += (_, _) => RunButtonCtl.IsEnabled = CanRun;
            // mit Löschen, Überschreiben oder ohne Papierkorb: Enter führt nie aus (mit keiner Umschalttaste, auch nicht auf dem Knopf)
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (!_destructive || e.Handled || e.Key != Key.Enter) return;
                Close(false);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }

        public SyncPreviewDialog(SyncSummary s, IReadOnlyList<SyncItem> items) : this()
        {
            var culture = FileColumns.Culture;
            CountsBlock.Text = L.F("Kopieren → {0} · Kopieren ← {1} · Verschieben {2} · Löschen {3} · Überschreiben {4} · {5}",
                s.CopyRight, s.CopyLeft, s.Moves, s.Deletes, s.Overwrites, Format.Size(s.Bytes, culture));
            var permanent = new HashSet<SyncItem>(s.NotUndoableItems, ReferenceEqualityComparer.Instance);
            var lines = new List<TextBlock>();
            foreach (SyncItem it in items.Where(i => i.Action != SyncAction.Ignore))
            {
                var t = new TextBlock { Text = SyncTexts.Line(it, permanent.Contains(it)), TextTrimming = TextTrimming.CharacterEllipsis };
                if (SyncTexts.IsDanger(it))
                {
                    t.Classes.Add(DangerClass);
                    t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(@"AitriDangerBackground"));
                }
                ToolTip.SetTip(t, t.Text);
                lines.Add(t);
            }
            ActionList.ItemsSource = lines;
            _needsConsent = s.AnyNotUndoable;
            if (_needsConsent)
            {
                NotUndoableBlock.Text = L.F("{0} Aktionen lassen sich nicht rückgängig machen (kein Papierkorb) – dort wird endgültig gelöscht bzw. überschrieben, und das Angleichen lässt sich nicht als Ganzes in einem Schritt zurücknehmen.", s.NotUndoable);
                NotUndoableBlock.IsVisible = true;
                UnderstoodBox.IsVisible = true;
            }
            _destructive = _needsConsent || s.Deletes > 0 || s.Overwrites > 0;
            if (_destructive)
            {
                RunButtonCtl.Classes.Add(DangerClass);
                CancelButtonCtl.IsDefault = true;
                _initial = CancelButtonCtl;
            }
            else
            {
                RunButtonCtl.Classes.Add(@"accent");
                RunButtonCtl.IsDefault = true;
                _initial = RunButtonCtl;
            }
            RunButtonCtl.IsEnabled = CanRun;
            AutomationProperties.SetName(this, HeadingText.Text);
        }

        bool CanRun => !_needsConsent || UnderstoodBox.IsChecked == true;

        // für Tests
        internal string CountsText => CountsBlock.Text ?? "";
        internal string NotUndoableText => NotUndoableBlock.IsVisible ? NotUndoableBlock.Text ?? "" : "";
        internal IReadOnlyList<TextBlock> Lines => (IReadOnlyList<TextBlock>)(ActionList.ItemsSource ?? new List<TextBlock>());
        internal CheckBox Understood => UnderstoodBox;
        internal Button RunButton => RunButtonCtl;
        internal Button CancelButton => CancelButtonCtl;

        public override void FocusInitial() => _initial.Focus(NavigationMethod.Tab);
    }
}
