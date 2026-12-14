using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Fragt einen Namen ab (Neuer Ordner, Neue Datei). Die Prüfung (reiner Text, ohne Dateisystem) läuft bei jedem Tastendruck; ein
    /// ungültiger Name ist sofort rot mit Grund. Enter oder OK liefern nur einen gültigen Namen, Esc oder Abbrechen null.
    /// </summary>
    public partial class NameDialog : Overlay
    {
        Func<string, string?> _validate = _ => null;
        string _initial = "";
        bool _typed;   // erst nach der ersten Eingabe meckern (ein leeres Feld beim Öffnen ist kein Fehler)

        public NameDialog()
        {
            InitializeComponent();
            OkButton.Click += (_, _) => Accept();
            CancelButton.Click += (_, _) => Cancel();
            Input.TextChanged += (_, _) =>
            {
                string text = Input.Text ?? "";
                if (!_typed && text == _initial) return;   // der vorbelegte Text (TextChanged kommt verzögert)
                _typed = true;
                ShowError(_validate(text));
            };
            // Enter im Feld: übernehmen (ungültig: bleibt offen) – nicht erst über den Standardknopf des Fensters
            Input.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                Accept();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }

        /// <param name="hint">Hinweis unter dem Feld (übersetzt), z. B. „Im zip wird nur nach Namen gesucht.“; null = keiner.</param>
        public NameDialog(string title, string initial, Func<string, string?> validate, string? hint = null) : this()
        {
            _validate = validate;
            HeadingText.Text = title;
            AutomationProperties.SetName(this, title);
            _initial = initial;
            Input.Text = initial;
            HintBlock.Text = hint;
            HintBlock.IsVisible = !string.IsNullOrEmpty(hint);
        }

        // für Tests
        internal string Heading => HeadingText.Text ?? "";
        internal string HintText => HintBlock.IsVisible ? HintBlock.Text ?? "" : "";
        internal TextBox NameBox => Input;
        internal string ErrorText => ErrorBlock.IsVisible ? ErrorBlock.Text ?? "" : "";

        public override void FocusInitial()
        {
            Input.Focus(NavigationMethod.Tab);
            Input.SelectAll();
        }

        void Accept()
        {
            string name = Input.Text ?? "";
            string? error = _validate(name);
            if (error != null)
            {
                _typed = true;
                ShowError(error);
                Input.Focus(NavigationMethod.Tab);
                return;
            }
            Close(name);
        }

        void ShowError(string? error)
        {
            bool show = error != null && _typed;
            ErrorBlock.Text = error;
            ErrorBlock.IsVisible = show;
            Input.Classes.Set("invalid", show);
        }
    }
}
