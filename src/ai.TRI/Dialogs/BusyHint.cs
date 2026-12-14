using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Wartehinweis mit „Abbrechen“ über dem Hauptfenster (<see cref="IUiHost.RunCancelableAsync{T}"/>), z. B. „Rückgängig wird geprüft …“, solange
    /// eine Vorprüfung länger dauert. Esc oder „Abbrechen“ (Standardknopf, hat den Fokus) schließen ihn mit dem Ergebnis null; die Arbeit
    /// dahinter wird dann abgebrochen. Ist die Arbeit fertig, schließt ihn das Programm (<see cref="Overlay.Cancel"/>).
    /// </summary>
    public sealed class BusyHint : Overlay
    {
        /// <summary>Leichte Auswahl am Ort: das Fenster bleibt hell.</summary>
        public override bool DimsBackground => false;

        readonly Button _cancel;

        public BusyHint(string text)
        {
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Top;
            Margin = new Thickness(0, 16, 0, 0);
            Width = 420;
            AutomationProperties.SetName(this, text);
            Text = text;
            _cancel = new Button { Content = L.T("Abbrechen"), IsDefault = true, MinWidth = 96, HorizontalAlignment = HorizontalAlignment.Right };
            _cancel.Click += (_, _) => RequestCancel();
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = L.T("Esc: abbrechen – es wird nichts verändert."), FontSize = 12, Classes = { "muted" } });
            panel.Children.Add(_cancel);
            var border = new Border { Padding = new Thickness(14, 12), Child = panel };
            border.Classes.Add("overlay");
            Content = border;
        }

        /// <summary>Der gezeigte Text (für Tests).</summary>
        internal string Text { get; }

        /// <summary>Der Knopf „Abbrechen“ (für Tests).</summary>
        internal Button CancelButton => _cancel;

        public override void FocusInitial() => _cancel.Focus(NavigationMethod.Tab);
    }
}
