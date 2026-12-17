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
    /// Umbenennen direkt in der Liste (F2 oder Klick auf den Namen des gewählten Eintrags): ein Textfeld über dem Namen der Cursorzeile (als
    /// Überlagerung, damit es die Tastatur hat). Markiert ist bei Dateien der Name ohne Endung, bei Ordnern alles; Tab springt zur Endung (und
    /// wieder zurück), Umschalt+Tab zum Namen. Ein getipptes Zeichen, das im Namen nicht erlaubt ist, kommt wie im Explorer gar nicht erst
    /// hinein: stattdessen der Hinweis mit allen verbotenen Zeichen. Was sonst ungültig ist (auch Eingefügtes), ist sofort rot mit dem Grund aus
    /// <see cref="IFileSystem.ValidateName"/>. Enter oder ein Klick daneben benennt um – über die übergebene Funktion, die nicht auf dem
    /// UI-Thread arbeitet; scheitert es, bleibt das Feld mit der Meldung offen. Esc bricht ab, außer während umbenannt wird. Ergebnis: der neue
    /// Name, null = nichts geändert.
    /// </summary>
    public sealed class InlineRename : Overlay
    {
        /// <summary>Leichte Auswahl am Ort: das Fenster bleibt hell.</summary>
        public override bool DimsBackground => false;

        const string InvalidClass = "invalid";
        /// <summary>Zuerst geprüft (Reihenfolge des Explorer-Hinweises), danach die übrigen druckbaren ASCII-Zeichen.</summary>
        const string ForbiddenProbe = "\\/:*?\"<>|";

        readonly TextBox _box;
        readonly TextBlock _error;
        readonly Border _errorFrame;
        readonly string _original;
        readonly bool _isDir;
        readonly Func<string, string?> _validate;
        readonly Func<string, Task<string?>> _rename;
        bool _busy;
        bool _keepHint;   // eben ein verbotenes Zeichen verworfen: das Einfügen des Rests lässt den Hinweis stehen
        string? _forbidden;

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
            _box.AddHandler(TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);
            _box.TextChanged += (_, _) =>
            {
                if (_busy) return;
                string? error = _validate(_box.Text ?? "");
                if (error != null || !_keepHint) ShowError(error);
                _keepHint = false;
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
        internal bool IsInvalid => _box.Classes.Contains(InvalidClass);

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

        /// <summary>
        /// Getippte Zeichen, die in keinem Namen stehen dürfen (gefragt bei <see cref="IFileSystem.ValidateName"/>, also je Betriebssystem
        /// richtig), verwirft das Feld wie der Explorer und zeigt den Hinweis mit allen verbotenen Zeichen; die übrigen Zeichen kommen hinein.
        /// </summary>
        void OnTextInput(object? sender, TextInputEventArgs e)
        {
            if (_busy || e.Text is not { Length: > 0 } text) return;
            var kept = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
                if (!IsForbidden(c)) kept.Append(c);
            if (kept.Length == text.Length) return;
            ShowHint(L.F("Ein Dateiname darf keines der folgenden Zeichen enthalten:\n{0}", ForbiddenChars()));
            if (kept.Length == 0) e.Handled = true;
            else
            {
                e.Text = kept.ToString();
                _keepHint = true;
            }
        }

        /// <summary>Ein Zeichen, das mitten in einem sonst gültigen Namen ungültig ist (Steuerzeichen meldet die Prüfung selbst).</summary>
        bool IsForbidden(char c) => c > ' ' && _validate("a" + c + "a") != null;

        /// <summary>Alle verbotenen Zeichen für den Hinweis, durch Leerzeichen getrennt (Windows: \ / : * ? " &lt; &gt; |).</summary>
        string ForbiddenChars()
        {
            if (_forbidden != null) return _forbidden;
            var all = new System.Collections.Generic.List<char>();
            foreach (char c in ForbiddenProbe)
                if (IsForbidden(c)) all.Add(c);
            for (char c = '!'; c <= '~'; c++)
                if (!all.Contains(c) && IsForbidden(c)) all.Add(c);
            return _forbidden = string.Join(" ", all);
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

        /// <summary>Klick neben das Feld: wie Enter (übernehmen; unverändert = abbrechen; scheitert es, bleibt das Feld mit der Meldung offen).</summary>
        internal override bool DismissByPointer(Action<string>? notify)
        {
            if (IsClosed) return false;
            if (!_busy) _ = CommitAsync();
            return !IsClosed;
        }

        /// <summary>Hinweis unter dem Feld, der Name selbst bleibt gültig (nicht rot).</summary>
        void ShowHint(string hint)
        {
            _error.Text = hint;
            _errorFrame.IsVisible = true;
            _box.Classes.Set(InvalidClass, false);
        }

        void ShowError(string? error)
        {
            _error.Text = error;
            _errorFrame.IsVisible = error != null;
            _box.Classes.Set(InvalidClass, error != null);
        }
    }
}
