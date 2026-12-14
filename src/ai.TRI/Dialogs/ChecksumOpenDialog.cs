using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Enter auf einer Prüfsummendatei (Konzept 5.3): „Prüfsummen prüfen“ (Standardknopf, Alt+P) prüft die Dateien, die sie nennt, „Öffnen“ (Alt+Ö) startet
    /// sie mit dem Standardprogramm; Esc tut nichts (Ergebnis null). Das Ergebnis ist ein <see cref="ChecksumOpen"/>.
    /// </summary>
    public sealed class ChecksumOpenDialog : Overlay
    {
        readonly Button _verify, _open;

        public ChecksumOpenDialog(string fileName)
        {
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Top;
            Margin = new Thickness(0, 16, 0, 0);
            Width = 520;
            string heading = L.T("Prüfsummendatei");
            AutomationProperties.SetName(this, heading);
            // eigener Text (nicht das „_Prüfen“ des Prüffensters): englisch „_Verify checksums“, passend zum Hinweis „Alt+V/O“
            _verify = new Button { Content = L.T("Prüfsummen _prüfen"), IsDefault = true, MinWidth = 110 };
            _verify.Classes.Add("accent");
            _open = new Button { Content = L.T("_Öffnen"), MinWidth = 110 };
            var cancel = new Button { Content = L.T("Abbrechen"), IsCancel = true, MinWidth = 96 };
            _verify.Click += (_, _) => Close(ChecksumOpen.Verify);
            _open.Click += (_, _) => Close(ChecksumOpen.Open);
            cancel.Click += (_, _) => Cancel();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            buttons.Children.Add(_verify);
            buttons.Children.Add(_open);
            buttons.Children.Add(cancel);
            var hint = new TextBlock { FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = L.T("Eingabe: prüfen · Alt+P/Ö: prüfen oder öffnen · Esc: nichts tun") };
            hint.Classes.Add("muted");
            var question = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = L.F("„{0}“ prüfen oder öffnen?", Format.Shorten(fileName)) };
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(new TextBlock { Text = heading, FontWeight = Avalonia.Media.FontWeight.SemiBold });
            panel.Children.Add(question);
            panel.Children.Add(buttons);
            panel.Children.Add(hint);
            var border = new Border { Padding = new Thickness(14, 12), Child = panel };
            border.Classes.Add("overlay");
            Content = border;
        }

        // für Tests
        internal Button VerifyButton => _verify;
        internal Button OpenButton => _open;

        public override void FocusInitial() => _verify.Focus(NavigationMethod.Tab);
    }
}
