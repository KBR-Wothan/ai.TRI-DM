using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Kleine Abfrage eines Dateimusters (Num+ markieren, Num− Markierung aufheben) oben in der Fenstermitte. Der Vorschlag ist markiert,
    /// Tippen ersetzt ihn; Enter liefert den Text, Esc bricht ab.
    /// </summary>
    public partial class PatternPrompt : Overlay
    {
        public PatternPrompt()
        {
            InitializeComponent();
            Pattern.AddHandler(KeyDownEvent, OnPatternKeyDown, RoutingStrategies.Tunnel);
        }

        public PatternPrompt(string title, string initial) : this()
        {
            Heading.Text = title;
            AutomationProperties.SetName(this, title);
            Pattern.Text = initial;
        }

        // für Tests
        internal string Title => Heading.Text ?? "";
        internal TextBox PatternBox => Pattern;

        public override void FocusInitial()
        {
            Pattern.Focus(NavigationMethod.Tab);
            Pattern.SelectAll();
        }

        void OnPatternKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter) Close(Pattern.Text ?? "");
            else if (e.Key == Key.Escape) Cancel();
            else return;
            e.Handled = true;
        }
    }
}
