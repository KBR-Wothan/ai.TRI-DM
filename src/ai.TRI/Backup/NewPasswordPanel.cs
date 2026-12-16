using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Views
{
    /// <summary>
    /// Bausteine der Dialoge der Verschlüsselung: verdecktes Kennwortfeld, Hinweis, Zeile mit Beschriftung, Fensterhintergrund.
    /// </summary>
    static class EncryptionUi
    {
        /// <summary>Verdecktes Eingabefeld für ein Kennwort, mit Namen für Bildschirmleser; nie ein Tooltip mit Inhalt.</summary>
        public static TextBox PasswordBox(string name)
        {
            var b = new TextBox { PasswordChar = '•', Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(b, name);
            return b;
        }

        public static TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Classes = { "muted" } };

        public static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

        public static TextBlock Message() => new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, MinHeight = 18 };

        /// <summary>Beschriftung mit Zugriffstaste, die auf das Feld zeigt, und das Feld darunter.</summary>
        public static StackPanel Field(string label, Control field)
        {
            var s = new StackPanel { Spacing = 2 };
            s.Children.Add(new Label { Content = label, Target = field, Padding = new Thickness(0) });
            s.Children.Add(field);
            return s;
        }

        public static StackPanel Buttons(params Control[] items)
        {
            var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (Control c in items) s.Children.Add(c);
            return s;
        }

        public static void Dress(Window w, double width, double height)
        {
            w.Width = width;
            w.Height = height;
            w.MinWidth = 420;
            w.MinHeight = 260;
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) w.Background = b;
        }
    }

    /// <summary>
    /// Wahl eines neuen Kennworts (Spec 4.8): erzeugen (Vorgabe; es steht danach auf dem Notfallblatt) oder selbst zweimal eingeben. Die Felder
    /// werden nach jedem <see cref="Take"/> geleert.
    /// </summary>
    sealed class NewPasswordPanel : StackPanel
    {
        readonly RadioButton _generate = new() { Content = L.T("Kennwort _erzeugen (empfohlen)"), IsChecked = true, GroupName = @"neues-kennwort" };
        readonly RadioButton _own = new() { Content = L.T("Kennwort selbst ein_geben"), GroupName = @"neues-kennwort" };
        readonly TextBox _password = EncryptionUi.PasswordBox(L.T("Kennwort"));
        readonly TextBox _repeat = EncryptionUi.PasswordBox(L.T("Kennwort wiederholen"));
        readonly StackPanel _fields = new() { Spacing = 6, Margin = new Thickness(24, 0, 0, 0) };

        public NewPasswordPanel()
        {
            Spacing = 6;
            Children.Add(_generate);
            Children.Add(EncryptionUi.Hint(L.T("30 Zeichen in sechs Gruppen, gut abzuschreiben; ai.TRI legt es geschützt für diesen Benutzer ab, und es steht auf dem Notfallblatt.")));
            Children.Add(_own);
            _fields.Children.Add(EncryptionUi.Field(L.T("_Kennwort:"), _password));
            _fields.Children.Add(EncryptionUi.Field(L.T("_Wiederholen:"), _repeat));
            _fields.Children.Add(EncryptionUi.Hint(L.F("Mindestens {0} Zeichen; nur Buchstaben ohne Umlaute, Ziffern und gängige Satzzeichen.", JobPasswords.MinLength)));
            Children.Add(_fields);
            _own.IsCheckedChanged += (_, _) => _fields.IsVisible = _own.IsChecked == true;
            _fields.IsVisible = false;
        }

        public RadioButton Generate => _generate;
        public RadioButton Own => _own;
        public TextBox Password => _password;
        public TextBox Repeat => _repeat;

        /// <summary>Das gewählte neue Kennwort, sonst null und der Grund in <paramref name="error"/>. Leert die Felder.</summary>
        public string? Take(out string? error)
        {
            error = null;
            if (_generate.IsChecked == true)
            {
                Clear();
                return JobPasswords.Generate();
            }
            string p = _password.Text ?? "", r = _repeat.Text ?? "";
            Clear();
            if (!string.Equals(p, r, System.StringComparison.Ordinal)) error = L.T("Die beiden Eingaben stimmen nicht überein. Bitte noch einmal.");
            else error = JobPasswords.EntryError(p);
            return error == null ? p : null;
        }

        public void Clear()
        {
            _password.Text = "";
            _repeat.Text = "";
        }
    }
}
