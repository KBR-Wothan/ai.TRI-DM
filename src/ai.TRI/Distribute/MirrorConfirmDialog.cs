using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Aitri.Views
{
    /// <summary>
    /// Bestätigung vor dem ersten echten Lauf eines Spiegels in ein neues oder geändertes Ziel (R4, Spec 4.3): je Ziel, was der eben gelaufene
    /// Probelauf ergab – wie viele Dateien kopiert, geändert und gelöscht würden, die ersten zu löschenden Pfade. Bestätigen lassen sich nur Ziele,
    /// deren Probelauf in Ordnung war (auch mit Warnungen). Ergebnis (<see cref="Window.ShowDialog{TResult}(Window)"/>): true = „Bestätigen und
    /// spiegeln“; Abbrechen, Esc oder Schließen = false. Vorgabe ist Abbrechen. Speichern und Starten macht der Aufrufer.
    /// </summary>
    public sealed class MirrorConfirmDialog : Window
    {
        readonly Button _confirm = new() { Content = L.T("Bestätigen und _spiegeln") };
        readonly Button _cancel = new() { Content = L.T("Ab_brechen"), IsCancel = true, IsDefault = true };
        readonly List<Control> _texts = [];

        public MirrorConfirmDialog(string jobName, IReadOnlyList<MirrorPreview> previews)
        {
            ArgumentNullException.ThrowIfNull(previews);
            Title = L.F("Erster Lauf von „{0}“ bestätigen", jobName);
            Width = 640;
            Height = 560;
            MinWidth = 420;
            MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (Application.Current?.TryFindResource(@"AitriWindowBackground", out object? bg) == true && bg is IBrush b) Background = b;

            var p = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            p.Children.Add(Text(L.T("Ein Spiegel macht das Ziel zur genauen Kopie der Quellen: Was dort nicht (mehr) in der Quelle ist, wird gelöscht. "
                + "Diese Ziele laufen zum ersten Mal, oder ihr Ort bzw. die Quellen haben sich seit der Bestätigung geändert. Der Probelauf ergab:")));
            foreach (MirrorPreview x in previews) p.Children.Add(Target(x));
            bool any = previews.Any(x => x.Ok);
            if (!any) p.Children.Add(Text(L.T("Kein Ziel lässt sich bestätigen – erst die Ursache beheben, dann noch einmal starten."), Brushes.Firebrick));
            else if (previews.Any(x => !x.Ok))
                p.Children.Add(Text(L.T("Ziele mit gescheitertem Probelauf bleiben unbestätigt; der Lauf lässt sie aus.")));

            _confirm.IsEnabled = any;
            if (previews.Any(x => x.Ok && x.Deleted > 0)) _confirm.Classes.Add("danger");
            ToolTip.SetTip(_confirm, L.T("Speichert die Bestätigung für diese Ziele und startet den Lauf. Ändern sich später Ort oder Quellen, wird erneut gefragt."));
            _confirm.Click += (_, _) => Close(true);
            _cancel.Click += (_, _) => Close(false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 0, 16, 16) };
            buttons.Children.Add(_confirm);
            buttons.Children.Add(_cancel);

            var dock = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Bottom);
            dock.Children.Add(buttons);
            dock.Children.Add(new ScrollViewer { Content = p });
            Content = dock;
        }

        /// <summary>Nur für Tests: die Knöpfe.</summary>
        internal (Button Confirm, Button Cancel) Parts => (_confirm, _cancel);

        /// <summary>Nur für Tests: alle angezeigten Texte in ihrer Reihenfolge.</summary>
        internal IReadOnlyList<string> Texts => _texts.Select(c => c switch
        {
            TextBlock t => t.Text ?? "",
            TextBox t => t.Text ?? "",
            _ => "",
        }).ToList();

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            _cancel.Focus(NavigationMethod.Tab);
        }

        Control Target(MirrorPreview x)
        {
            var s = new StackPanel { Spacing = 4, Margin = new Thickness(0, 6, 0, 0) };
            s.Children.Add(Text(x.TargetName, weight: FontWeight.SemiBold));
            if (!x.Ok)
            {
                s.Children.Add(Text(L.F("Kann nicht bestätigt werden – der Probelauf ergab: {0}", x.Result), Brushes.Firebrick));
                return s;
            }
            s.Children.Add(Text(L.F("{0} kopieren, {1} ändern, {2} löschen", x.New, x.Changed, x.Deleted)));
            if (x.Deleted == 0) return s;
            string more = x.Deleted > x.Deletes.Count ? Environment.NewLine + L.F("… und {0} weitere", x.Deleted - x.Deletes.Count) : "";
            var list = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                FontFamily = new FontFamily(@"Consolas, Menlo, monospace"),
                MaxHeight = 220,
                Text = string.Join(Environment.NewLine, x.Deletes) + more,
            };
            AutomationProperties.SetName(list, L.F("Zu löschen am Ziel „{0}“", x.TargetName));
            s.Children.Add(Text(x.Deleted > x.Deletes.Count ? L.F("Am Ziel gelöscht würden (die ersten {0}):", x.Deletes.Count) : L.T("Am Ziel gelöscht würden:")));
            s.Children.Add(list);
            _texts.Add(list);
            return s;
        }

        TextBlock Text(string text, IBrush? color = null, FontWeight weight = FontWeight.Normal)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = weight };
            if (color != null) t.Foreground = color;
            _texts.Add(t);
            return t;
        }
    }
}
