using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Aitri.Views
{
    /// <summary>
    /// „Kopie holen“ aus dem Zielvergleich (Spec 4.10): sagt, was vom Ziel geholt wird, und fragt nach dem Zielordner (Vorgabe: Ordner des aktiven
    /// Panels, änderbar, „Durchsuchen …“). Was gegen den Ordner spricht (<see cref="ITargetCompareSource.FetchProblem"/>: in oder über einer Quelle,
    /// im Ziel, kein vollständiger Pfad, Ziel inzwischen entfernt), steht gleich beim Tippen darunter – geprüft im Hintergrund; „Holen“ geht erst
    /// ohne Einwand und prüft vor dem Schließen noch einmal. Ergebnis: der gewählte Ordner (dann startet die Ansicht einen Auftrag der
    /// Warteschlange) oder null.
    /// </summary>
    public sealed class FetchDialog : Window
    {
        static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(200);

        readonly ITargetCompareSource _source;
        readonly TextBox _folder = new() { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        readonly Button _browse = new() { Content = L.T("_Durchsuchen …") };
        readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly Button _ok = new() { Content = L.T("_Holen"), IsDefault = true, Classes = { "accent" }, IsEnabled = false };
        readonly Button _cancel = new() { Content = L.T("Ab_brechen"), IsCancel = true };
        // Prüfungen in Folge: nur das Ergebnis der letzten zählt; bis zur ersten gilt der Ordner als ungeprüft
        int _checks;
        bool _checking = true, _busy, _closed;

        /// <param name="source">Der offene Zielvergleich.</param>
        /// <param name="what">Was geholt wird (Pfad in der Ansicht, z. B. „Docs/2024/a.txt“).</param>
        /// <param name="folder">Vorgabe für den Zielordner (Ordner des aktiven Panels; leer = keiner).</param>
        public FetchDialog(ITargetCompareSource source, string what, string folder)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            ArgumentNullException.ThrowIfNull(what);
            Title = L.T("Kopie holen");
            EncryptionUi.Dress(this, 640, 330);

            ToolTip.SetTip(_ok, L.T("Holt die Kopie als Auftrag der Warteschlange (Fortschritt und Abbruch dort)."));
            ToolTip.SetTip(_browse, L.T("Einen Ordner wählen"));

            var p = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            p.Children.Add(EncryptionUi.Text(L.F("Holt „{0}“ vom Ziel „{1}“ in einen eigenen Ordner.", what, source.RightTitle)));
            p.Children.Add(EncryptionUi.Hint(L.T("Vorhandene Dateien werden nie überschrieben – eine Kopie heißt dann z. B. „a (2).txt“. An den Quellen und am Ziel ändert sich nichts.")));
            var row = new DockPanel();
            DockPanel.SetDock(_browse, Dock.Right);
            _browse.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(_browse);
            row.Children.Add(_folder);
            var field = new StackPanel { Spacing = 2 };
            field.Children.Add(new Label { Content = L.T("_Zielordner:"), Target = _folder, Padding = new Thickness(0) });
            field.Children.Add(row);
            AutomationProperties.SetName(_folder, L.T("Zielordner"));
            p.Children.Add(field);
            p.Children.Add(_message);

            var buttons = EncryptionUi.Buttons(_ok, _cancel);
            buttons.Margin = new Thickness(16, 0, 16, 16);
            var dock = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Bottom);
            dock.Children.Add(buttons);
            dock.Children.Add(p);
            Content = dock;

            _folder.Text = folder ?? "";
            // live: nach einer kurzen Pause im Tippen (die Prüfung liest den Job)
            _folder.TextChanged += async (_, _) => await CheckAsync(pause: true);
            _browse.Click += async (_, _) => await BrowseAsync();
            _ok.Click += async (_, _) => await OkAsync();
            _cancel.Click += (_, _) => Close(null);
            Opened += async (_, _) =>
            {
                _folder.Focus();
                await CheckAsync();
            };
            Closed += (_, _) => _closed = true;
        }

        /// <summary>Nur für Tests: die Bedienelemente und ob gerade geprüft wird.</summary>
        internal (TextBox Folder, Button Browse, TextBlock Message, Button Ok, Button Cancel) Parts => (_folder, _browse, _message, _ok, _cancel);

        internal bool Checking => _checking;

        /// <summary>Ordnerwahl (Tests: ersetzt); null = abgebrochen.</summary>
        internal Func<Window, Task<string?>> PickFolder { get; set; } = PickAsync;

        static async Task<string?> PickAsync(Window owner)
        {
            IStorageFolder? f = (await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Zielordner für die Kopie"), AllowMultiple = false }))
                .FirstOrDefault();
            if (f == null) return null;
            using (f) return f.TryGetLocalPath();
        }

        string Folder => (_folder.Text ?? "").Trim();

        void Say(string text, bool error)
        {
            _message.Text = text;
            _message.Foreground = error ? Brushes.Firebrick : null;
        }

        /// <summary>Prüft den Ordner im Hintergrund; nur das Ergebnis der letzten Prüfung zählt.</summary>
        async Task<string?> CheckAsync(bool pause = false)
        {
            int mine = ++_checks;
            _checking = true;
            _ok.IsEnabled = false;
            if (pause)
            {
                await Task.Delay(TypingPause);
                if (_closed || mine != _checks) return null;
            }
            string dir = Folder;
            string? problem;
            try
            {
                problem = dir.Length == 0 ? L.T("Bitte einen Zielordner wählen.") : await Task.Run(() => _source.FetchProblem(dir));
            }
            catch (Exception e)
            {
                problem = e.Message;
            }
            if (_closed || mine != _checks) return problem;
            _checking = false;
            Say(problem ?? L.T("Der Ordner passt."), problem != null);
            _ok.IsEnabled = problem == null && !_busy;
            return problem;
        }

        async Task BrowseAsync()
        {
            string? picked = await PickFolder(this);
            if (picked != null && !_closed) _folder.Text = picked;
        }

        async Task OkAsync()
        {
            if (_busy) return;
            _busy = true;
            _ok.IsEnabled = _browse.IsEnabled = false;
            try
            {
                string dir = Folder;
                // unmittelbar vor dem Start noch einmal: der Ordner oder der Job kann sich inzwischen geändert haben
                if (await CheckAsync() is null && !_closed && dir == Folder) Close(dir);
            }
            finally
            {
                _busy = false;
                if (!_closed)
                {
                    _browse.IsEnabled = true;
                    _ok.IsEnabled = !_checking && _message.Foreground == null && Folder.Length > 0;
                }
            }
        }
    }
}
