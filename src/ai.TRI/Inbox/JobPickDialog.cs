using System.Collections.Generic;
using System.Linq;
using Aitri.Dialogs;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Aitri.Inbox
{
    /// <summary>
    /// Wahl eines Jobs für die Befehle des Belegeingangs, wenn es mehrere gibt (<see cref="IUiHost.PickJobAsync"/>): Überlagerung oben in der
    /// Fenstermitte, eine Zeile je Job. ↑/↓, Pos1/Ende wählen, Eingabe (oder Klick) liefert den Namen, Esc bricht ab.
    /// </summary>
    public sealed class JobPickDialog : Overlay
    {
        readonly IReadOnlyList<string> _names;
        readonly PickList _list = new() { MaxHeight = 360 };

        public JobPickDialog(IReadOnlyList<string> jobNames)
        {
            _names = jobNames;
            Focusable = true;
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Top;
            Margin = new Thickness(0, 16, 0, 0);
            Width = 420;
            string heading = L.T("Welcher Job?");
            AutomationProperties.SetName(this, heading);
            _list.SetRows(jobNames.Select(n => ((Control)new TextBlock { Text = n, Margin = new Thickness(10, 3) }, true)).ToList(), 0);
            _list.RowClicked += Choose;
            var panel = new DockPanel();
            var title = new TextBlock { Text = heading, FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(10, 4, 10, 6) };
            DockPanel.SetDock(title, Dock.Top);
            var help = new TextBlock { Text = L.T("Eingabe: wählen · Esc: abbrechen"), FontSize = 12, Margin = new Thickness(10, 6, 10, 2), Classes = { "muted" } };
            DockPanel.SetDock(help, Dock.Bottom);
            panel.Children.Add(title);
            panel.Children.Add(help);
            panel.Children.Add(_list);
            var border = new Border { Padding = new Thickness(6), Child = panel };
            border.Classes.Add("overlay");
            Content = border;
        }

        /// <summary>Die gewählte Zeile (für Tests).</summary>
        internal int SelectedIndex => _list.SelectedIndex;

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Down: _list.Move(1); break;
                case Key.Up: _list.Move(-1); break;
                case Key.Home: _list.Select(0); break;
                case Key.End: _list.Select(_list.Count - 1); break;
                case Key.Enter: Choose(_list.SelectedIndex); break;
                default: return;
            }
            e.Handled = true;
        }

        void Choose(int i)
        {
            if (i >= 0 && i < _names.Count) Close(_names[i]);
        }
    }
}
