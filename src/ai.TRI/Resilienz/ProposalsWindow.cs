using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using Aitri.Resilienz;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Views
{
    /// <summary>
    /// Vorschläge zum Umbenennen aus „Prüfen“ (U3, Teil 2: Namen reparieren, Namen kürzen, Pfade kürzen): je Zeile ein Haken, der alte und der
    /// neue Name (änderbar) und Grund samt Herkunft (Regeln, abgeschnitten, KI, von Hand). Nicht automatisch kürzbare Einträge stehen ohne
    /// Haken da. „Umbenennen“ schließt mit true; geändert wird erst danach im Prüffenster.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class ProposalsWindow : Window
    {
        const string Widths = @"28,260,*,*,260";
        readonly IReadOnlyList<RenameProposal> _props;
        readonly List<(RenameProposal P, CheckBox Box, TextBox Name)> _rows = new();
        readonly Button _okButton = new() { Content = L.T("_Umbenennen"), Classes = { "accent" } };
        readonly Button _cancelButton = new() { Content = L.T("Abbrechen"), IsCancel = true };
        readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };

        public ProposalsWindow(string title, IReadOnlyList<RenameProposal> props, string? note)
        {
            _props = props;
            Title = title;
            Width = 1180;
            Height = 640;
            MinWidth = 700;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;

            var head = new Grid { ColumnDefinitions = new ColumnDefinitions(Widths), Margin = new Thickness(4, 0, 0, 4) };
            string[] titles = { "", L.T("Ordner"), L.T("Bisher"), L.T("Neu"), L.T("Grund") };
            for (int i = 0; i < titles.Length; i++)
            {
                var t = new TextBlock { Text = titles[i], FontWeight = FontWeight.SemiBold };
                Grid.SetColumn(t, i);
                head.Children.Add(t);
            }
            DockPanel.SetDock(head, Dock.Top);

            var rows = new StackPanel { Spacing = 2 };
            foreach (RenameProposal p in props)
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions(Widths) };
                var box = new CheckBox { IsChecked = p.Checked && !p.Manual, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(box, p.OldName);
                var dir = new TextBlock { Text = p.Dir, TextTrimming = TextTrimming.LeadingCharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                ToolTip.SetTip(dir, p.Dir);
                var old = new TextBlock { Text = p.OldName, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                ToolTip.SetTip(old, p.OldName);
                var name = new TextBox { Text = p.NewName, Margin = new Thickness(0, 0, 8, 0) };
                AutomationProperties.SetName(name, L.F("Neuer Name für {0}", p.OldName));
                string why = p.Manual ? p.Reason : p.Reason + " · " + p.OriginShort();
                var reason = new TextBlock { Text = why, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } };
                ToolTip.SetTip(reason, string.Join("\n", new[] { why, p.AiNote is { Length: > 0 } n ? AiNames.Tag(n) : null }.Concat(p.Steps).Where(x => !string.IsNullOrEmpty(x))));
                name.TextChanged += (_, _) =>
                {
                    if (!string.Equals(name.Text, p.NewName, StringComparison.Ordinal)) box.IsChecked = (name.Text ?? "").Trim().Length > 0;
                    UpdateCount();
                };
                box.IsCheckedChanged += (_, _) => UpdateCount();
                Control[] cells = { box, dir, old, name, reason };
                for (int i = 0; i < cells.Length; i++)
                {
                    Grid.SetColumn(cells[i], i);
                    g.Children.Add(cells[i]);
                }
                _rows.Add((p, box, name));
                rows.Children.Add(g);
            }
            var scroll = new ScrollViewer { Content = rows, Margin = new Thickness(4, 0, 0, 0) };

            var hint = new TextBlock
            {
                Text = (note != null ? note + "\n" : "") + L.T("Geändert wird erst mit „Umbenennen“; alles lässt sich danach im Hauptfenster über Rückgängig zurücknehmen."),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Classes = { "muted" }, Margin = new Thickness(0, 6, 0, 0),
            };
            DockPanel.SetDock(hint, Dock.Bottom);

            var all = new Button { Content = L.T("_Alle") };
            var none = new Button { Content = L.T("_Keine") };
            all.Click += (_, _) => SetAll(true);
            none.Click += (_, _) => SetAll(false);
            var buttons = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            left.Children.Add(all);
            left.Children.Add(none);
            left.Children.Add(_count);
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(_okButton);
            right.Children.Add(_cancelButton);
            DockPanel.SetDock(left, Dock.Left);
            buttons.Children.Add(left);
            buttons.Children.Add(right);
            DockPanel.SetDock(buttons, Dock.Bottom);

            var root = new DockPanel { Margin = new Thickness(10) };
            root.Children.Add(head);
            root.Children.Add(hint);
            root.Children.Add(buttons);
            root.Children.Add(scroll);
            Content = root;

            _okButton.Click += (_, _) => Accept();
            _cancelButton.Click += (_, _) => Close(false);
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None) { e.Handled = true; Close(false); }
            }, RoutingStrategies.Tunnel);
            Opened += (_, _) => _okButton.Focus(NavigationMethod.Tab);
            UpdateCount();
        }

        /// <summary>Wie viele Zeilen umbenannt werden (Haken und ein anderer Name).</summary>
        internal int Chosen => _rows.Count(r => r.Box.IsChecked == true && !string.Equals((r.Name.Text ?? "").Trim(), r.P.OldName, StringComparison.Ordinal));

        void SetAll(bool on)
        {
            foreach (var r in _rows) r.Box.IsChecked = on && !string.Equals((r.Name.Text ?? "").Trim(), r.P.OldName, StringComparison.Ordinal);
        }

        void UpdateCount()
        {
            int n = Chosen;
            _count.Text = L.F("{0} von {1} gewählt", n, _rows.Count);
            _okButton.IsEnabled = n > 0;
        }

        /// <summary>Übernimmt Haken und geänderte Namen in die Vorschläge und schließt mit true.</summary>
        internal void Accept()
        {
            foreach (var (p, box, name) in _rows)
            {
                string n = (name.Text ?? "").Trim();
                if (!string.Equals(n, p.NewName, StringComparison.Ordinal) && n.Length > 0)
                {
                    p.NewName = Rules.RepairName(n, p.IsDir);
                    p.Origin = Origin.Manual;
                }
                p.Checked = box.IsChecked == true;
            }
            Close(true);
        }
    }
}
