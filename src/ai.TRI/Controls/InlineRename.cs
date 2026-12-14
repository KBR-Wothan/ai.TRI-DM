using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Controls
{
    /// <summary>
    /// Umbenennen direkt in der Liste (F2): ein Textfeld über dem Namen der Cursorzeile (als Überlagerung, damit es die Tastatur hat).
    /// Markiert ist der Name ohne Endung; Tab springt zur Endung (und wieder zurück), Umschalt+Tab zum Namen. Ungültige Zeichen sind sofort
    /// rot mit dem Grund aus <see cref="IFileSystem.ValidateName"/>. Enter benennt um – über die übergebene Funktion, die nicht auf dem
    /// UI-Thread arbeitet; scheitert es, bleibt das Feld mit der Meldung offen. Esc (oder ein Klick daneben) bricht ab, außer während
    /// umbenannt wird. Ergebnis: der neue Name, null = nichts geändert.
    /// </summary>
    public sealed class InlineRename : Overlay
    {
        /// <summary>Leichte Auswahl am Ort: das Fenster bleibt hell.</summary>
        public override bool DimsBackground => false;

        const string InvalidClass = "invalid";

        readonly TextBox _box;
        readonly TextBlock _error;
        readonly Border _errorFrame;
        readonly string _original;
        readonly bool _isDir;
        readonly Func<string, string?> _validate;
        readonly Func<string, Task<string?>> _rename;
        bool _busy;

        /// <param name="name">Bisheriger Name.</param>
        /// <param name="isDir">Ordner: Tab markiert keine „Endung“.</param>
        /// <param name="validate">Reine Textprüfung (null = gültig), läuft bei jedem Tastendruck.</param>
        /// <param name="rename">Benennt um und liefert null oder die Meldung, warum nicht (läuft nicht auf dem UI-Thread).</param>
        public InlineRename(string name, bool isDir, Func<string, string?> validate, Func<string, Task<string?>> rename)
        {
            _original = name;
            _isDir = isDir;
            _validate = validate;
            _rename = rename;
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
            AutomationProperties.SetName(this, L.T("Umbenennen"));
            _box = new TextBox { Text = name, MinHeight = 0, Padding = new Thickness(4, 1), VerticalContentAlignment = VerticalAlignment.Center };
            _box.Classes.Add("inlinerename");
            AutomationProperties.SetName(_box, L.T("Neuer Name"));
            _error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            _error.Classes.Add("error");
            _errorFrame = new Border { Child = _error, IsVisible = false, Padding = new Thickness(6, 3), Margin = new Thickness(0, 2, 0, 0) };
            _errorFrame.Classes.Add("overlay");
            Content = new StackPanel { Children = { _box, _errorFrame } };
            _box.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            _box.TextChanged += (_, _) =>
            {
                if (!_busy) ShowError(_validate(_box.Text ?? ""));
            };
        }

        /// <summary>Höhe des Textfelds (= Zeilenhöhe der Liste).</summary>
        public double RowHeight
        {
            get => _box.Height;
            set => _box.Height = value;
        }

        /// <summary>Schrift wie in der Liste.</summary>
        public void SetFont(FontFamily family, double size)
        {
            _box.FontFamily = family;
            _box.FontSize = size;
        }

        // für Tests
        internal TextBox Box => _box;
        internal string ErrorText => _error.Text ?? "";
        internal bool ErrorVisible => _errorFrame.IsVisible;

        protected override bool CanCancel => !_busy;

        public override void FocusInitial()
        {
            _box.Focus(NavigationMethod.Tab);
            SelectStem();
        }

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                    _ = CommitAsync();
                    break;
                case Key.Tab when e.KeyModifiers == KeyModifiers.None:
                    if (IsStemSelected()) SelectExtension();
                    else SelectStem();
                    break;
                case Key.Tab when e.KeyModifiers == KeyModifiers.Shift:
                    SelectStem();
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }

        /// <summary>Stelle des Punkts vor der Endung im aktuellen Text; -1 ohne Endung (auch bei Ordnern und „.gitignore“).</summary>
        int ExtensionDot()
        {
            string t = _box.Text ?? "";
            int dot = _isDir ? -1 : t.LastIndexOf('.');
            return dot > 0 ? dot : -1;
        }

        void SelectStem()
        {
            int dot = ExtensionDot();
            Select(0, dot < 0 ? (_box.Text ?? "").Length : dot);
        }

        void SelectExtension()
        {
            int dot = ExtensionDot();
            int len = (_box.Text ?? "").Length;
            if (dot < 0) Select(0, len);
            else Select(dot + 1, len);
        }

        bool IsStemSelected()
        {
            int dot = ExtensionDot();
            int end = dot < 0 ? (_box.Text ?? "").Length : dot;
            return Math.Min(_box.SelectionStart, _box.SelectionEnd) == 0 && Math.Max(_box.SelectionStart, _box.SelectionEnd) == end;
        }

        void Select(int start, int end)
        {
            _box.SelectionStart = start;
            _box.SelectionEnd = end;
        }

        async Task CommitAsync()
        {
            if (_busy) return;
            string name = _box.Text ?? "";
            if (string.Equals(name, _original, StringComparison.Ordinal))
            {
                Cancel();   // nichts geändert
                return;
            }
            string? error = _validate(name);
            if (error == null)
            {
                _busy = true;
                _box.IsReadOnly = true;
                try { error = await _rename(name); }
                catch (Exception ex)
                {
                    // bewusst jede Ausnahme: das Feld bleibt mit der Meldung offen, der Nutzer entscheidet
                    Trace.TraceError("InlineRename: " + ex);
                    error = ex.Message;
                }
                finally
                {
                    _busy = false;
                    _box.IsReadOnly = false;
                }
                if (error == null)
                {
                    Close(name);
                    return;
                }
            }
            ShowError(error);
            _box.Focus(NavigationMethod.Tab);
        }

        void ShowError(string? error)
        {
            _error.Text = error;
            _errorFrame.IsVisible = error != null;
            _box.Classes.Set(InvalidClass, error != null);
        }
    }
}
