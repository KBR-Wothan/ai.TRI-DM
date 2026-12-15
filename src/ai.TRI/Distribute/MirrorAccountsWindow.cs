using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Views
{
    /// <summary>
    /// Cloud-Konten für „Daten verteilen“ (Plan U4): Liste der eingerichteten Konten, neues Konto (Ziel-Assistent), neu anmelden (abgelaufene
    /// Anmeldung), abmelden (nur, wenn kein Ziel das Konto nutzt). Die Anmeldedaten liegen verschlüsselt bei rclone, nicht in ai.TRI.
    /// </summary>
    public sealed class MirrorAccountsWindow : Window
    {
        readonly IMirrorHost _host;
        readonly ListBox _list = new() { Height = 180 };
        readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly Button _relogin = new() { Content = L.T("Neu _anmelden") };
        readonly Button _signOut = new() { Content = L.T("Ab_melden …") };
        IReadOnlyList<MirrorAccount> _accounts = [];
        int _loadSeq;

        public MirrorAccountsWindow(IMirrorHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            Title = L.T("Cloud-Konten");
            Width = 560;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;

            var p = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            p.Children.Add(new TextBlock
            {
                Text = L.T("Konten bei Dropbox, OneDrive und Google Drive für Cloud-Ziele. Die Anmeldung liegt verschlüsselt auf diesem Rechner."),
                TextWrapping = TextWrapping.Wrap,
            });
            AutomationProperties.SetName(_list, L.T("Cloud-Konten"));
            p.Children.Add(_list);
            p.Children.Add(_status);
            var add = new Button { Content = L.T("_Neu …") };
            var close = new Button { Content = L.T("_Schließen"), IsCancel = true };
            add.Click += async (_, _) => await AddAsync();
            _relogin.Click += async (_, _) => await ReloginAsync();
            _signOut.Click += async (_, _) => await SignOutAsync();
            close.Click += (_, _) => Close();
            _list.SelectionChanged += (_, _) => UpdateButtons();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(add);
            buttons.Children.Add(_relogin);
            buttons.Children.Add(_signOut);
            buttons.Children.Add(close);
            p.Children.Add(buttons);
            Content = p;
            Opened += async (_, _) => await LoadAsync(null);
        }

        /// <summary>Nur für Tests: Liste, Meldung, Knöpfe.</summary>
        internal (ListBox List, TextBlock Status, Button Relogin, Button SignOut) Parts => (_list, _status, _relogin, _signOut);

        /// <summary>Nur für Tests: die geladenen Konten.</summary>
        internal IReadOnlyList<MirrorAccount> Accounts => _accounts;

        /// <summary>Liest die Konten neu und wählt <paramref name="select"/> (Remote) aus.</summary>
        internal async Task LoadAsync(string? select)
        {
            int seq = ++_loadSeq;
            IReadOnlyList<MirrorAccount> list;
            string? error = null;
            try { list = await Task.Run(() => _host.Accounts().ToList()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                list = [];
                error = L.F("Die Kontenliste ist nicht lesbar: {0}", e.Message);
            }
            if (seq != _loadSeq) return;   // ein späteres Neuladen gilt
            _accounts = list;
            if (error != null) _status.Text = error;
            _list.ItemsSource = _accounts.Count == 0
                ? [L.T("Noch kein Konto eingerichtet.")]
                : _accounts.Select(a => L.F("{0} ({1})", a.Name, MirrorJobDialog.KindText(a.Kind))).ToList();
            int i = select == null ? -1 : _accounts.ToList().FindIndex(a => string.Equals(a.Remote, select, StringComparison.OrdinalIgnoreCase));
            _list.SelectedIndex = _accounts.Count == 0 ? -1 : Math.Max(0, i);
            UpdateButtons();
        }

        MirrorAccount? Selected => _list.SelectedIndex >= 0 && _list.SelectedIndex < _accounts.Count ? _accounts[_list.SelectedIndex] : null;

        void UpdateButtons() => _relogin.IsEnabled = _signOut.IsEnabled = Selected != null;

        async Task AddAsync()
        {
            MirrorAccount? a = await new MirrorAccountDialog(_host, null, _accounts).ShowDialog<MirrorAccount?>(this);
            if (a == null) return;
            _status.Text = L.F("„{0}“ ist angemeldet.", a.Name);
            await LoadAsync(a.Remote);
        }

        async Task ReloginAsync()
        {
            if (Selected is not { } sel) return;
            MirrorAccount? a = await new MirrorAccountDialog(_host, sel, _accounts).ShowDialog<MirrorAccount?>(this);
            if (a == null) return;
            _status.Text = L.F("„{0}“ ist neu angemeldet.", a.Name);
            await LoadAsync(a.Remote);
        }

        async Task SignOutAsync()
        {
            if (Selected is not { } a) return;
            bool yes = await ConfirmDialog.AskAsync(this,
                L.F("„{0}“ abmelden? Die Anmeldung wird von diesem Rechner entfernt; die Dateien beim Anbieter bleiben.", a.Name),
                L.T("Ab_melden"), L.T("B_ehalten"), yesIsDefault: false);
            if (!yes) return;
            string? why;
            try { why = await Task.Run(() => _host.SignOut(a)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException) { why = e.Message; }
            await LoadAsync(null);
            _status.Text = why ?? L.F("„{0}“ ist abgemeldet.", a.Name);
        }
    }
}
