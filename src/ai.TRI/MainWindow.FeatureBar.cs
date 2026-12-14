using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Aitri
{
    /// <summary>
    /// Hauptfenster: Bereichsleiste unter der Titelleiste. Je Funktionsbereich ein Knopf, der ein Menü öffnet: Dateien, Belege, Wissen,
    /// Ziele &amp; Aufgaben, Daten verteilen, Resilienz (Prüfen, Daten sichern). Die Einträge sind vorhandene Befehle der Befehlspalette und laufen
    /// wie Titelleiste und F-Tasten-Leiste über den <see cref="KeyRouter"/> (nicht verfügbar: Grund in der Meldungszeile). Was es noch nicht
    /// gibt, steht ausgegraut mit „kommt noch“ im Menü – es wird nichts dafür ausgeführt. Die Knöpfe nehmen keinen Fokus. Menütexte folgen
    /// Sprache und Tastenbelegung („Befehlsname (Taste)“); nach Sprachwechsel oder geänderter Belegung wird die Leiste neu aufgebaut.
    /// Strg+1 … Strg+6 (Mac Cmd+1 … Cmd+6, <see cref="KeyMap.AreaOf"/>) öffnen die Menüs in der Reihenfolge der Leiste; der Tooltip nennt
    /// die Taste, und solange Strg bzw. Cmd gedrückt ist, zeigt jeder Knopf seine Ziffer.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>Ein Eintrag im Bereichsmenü: ein Befehl (Id) oder etwas Geplantes (nur Text, ausgegraut).</summary>
        public sealed record FeatureItem(string? CommandId, string? Planned = null);

        /// <summary>Ein Funktionsbereich mit seinem Menü.</summary>
        public sealed record FeatureArea(string Name, IReadOnlyList<FeatureItem> Items);

        /// <summary>Die Bereiche in ihrer Reihenfolge (deutsche Texte, übersetzt beim Aufbau).</summary>
        public static readonly IReadOnlyList<FeatureArea> FeatureAreas = new[]
        {
            new FeatureArea("Dateien", new[]
            {
                new FeatureItem("compare.folders"), new FeatureItem("undo.history"), new FeatureItem("app.palette"),
            }),
            new FeatureArea("Belege", new[]
            {
                new FeatureItem("inbox.open"), new FeatureItem("inbox.runNow"), new FeatureItem("inbox.newJob"), new FeatureItem("inbox.editJob"),
                new FeatureItem("ki.organize"),
            }),
            new FeatureArea("Wissen", new[]
            {
                new FeatureItem("overview.open"), new FeatureItem("bestand.open"), new FeatureItem("payments.open"),
            }),
            new FeatureArea("Ziele & Aufgaben", new[] { new FeatureItem("tasks.open") }),
            new FeatureArea("Daten verteilen", new[] { new FeatureItem(null, "Spiegeln (kommt noch)") }),
            new FeatureArea("Resilienz", new[]
            {
                new FeatureItem("check.audit"), new FeatureItem("check.auditFolder"),
                new FeatureItem(null, "Daten sichern (kommt noch)"),
            }),
        };

        KeyRouter? _featureRouter;
        bool _areaDigitsShown;
        const string AreaBadgeClass = @"areaKey";

        bool Mac => Keys.Template == KeyMapTemplates.Mac;

        /// <summary>Die Taste des n-ten Bereichs (ab 1): Strg+n, Mac Cmd+n.</summary>
        KeyChord AreaChord(int n) => new(Mac ? Mods.Meta : Mods.Ctrl, "D" + n);

        /// <summary>Öffnet das Menü des Bereichs (0 = erster); false, wenn es ihn nicht gibt.</summary>
        internal bool OpenArea(int index)
        {
            if (index < 0 || index >= FeatureBar.Children.Count || FeatureBar.Children[index] is not Button { Flyout: { } flyout } button) return false;
            flyout.ShowAt(button);
            return true;
        }

        /// <summary>
        /// Vor allen anderen Tasten: Strg+Ziffer (Mac Cmd+Ziffer) öffnet das Menü des Bereichs – nicht, solange ein Dialog offen ist. Strg bzw.
        /// Cmd gedrückt/losgelassen: Ziffern in den Knöpfen ein/aus.
        /// </summary>
        bool HandleAreaKeys(KeyEventArgs e, bool down)
        {
            bool modifier = Mac ? e.Key is Key.LWin or Key.RWin : e.Key is Key.LeftCtrl or Key.RightCtrl;
            if (modifier)
            {
                ShowAreaDigits(down && Overlays.Current == null);
                return false;
            }
            if (!down || Overlays.Current != null || AvaloniaKeys.ToChord(e) is not { } chord) return false;
            if (chord.Mods != (Mac ? Mods.Meta : Mods.Ctrl)) return false;   // nur Strg+Ziffer bzw. Cmd+Ziffer allein
            int area = Keys.AreaOf(chord);
            if (area < 0) return false;
            ShowAreaDigits(false);
            return OpenArea(area);
        }

        void ShowAreaDigits(bool show)
        {
            if (show == _areaDigitsShown) return;
            _areaDigitsShown = show;
            int n = 0;
            foreach (Control c in FeatureBar.Children)
            {
                n++;
                if (c is Button { Content: StackPanel p } && p.Children.OfType<Border>().FirstOrDefault(b => b.Classes.Contains(AreaBadgeClass)) is { } badge)
                    badge.IsVisible = show && n <= KeyMap.AreaKeys;
            }
        }

        /// <summary>Für Tests: werden die Ziffern gerade gezeigt?</summary>
        internal bool AreaDigitsShown => _areaDigitsShown;

        void InitFeatureBar(KeyRouter router)
        {
            _featureRouter = router;
            RefreshFeatureBar();
        }

        /// <summary>Leiste (neu) aufbauen: Knöpfe mit Menüs, Texte in der aktuellen Sprache, Tasten nach der geltenden Belegung.</summary>
        void RefreshFeatureBar()
        {
            if (_rt == null || _featureRouter == null) return;
            KeyRouter router = _featureRouter;
            FeatureBar.Children.Clear();
            foreach (FeatureArea area in FeatureAreas)
            {
                var items = new List<MenuItem>();
                foreach (FeatureItem item in area.Items)
                {
                    if (item.CommandId is { } id)
                    {
                        if (!_rt.Commands.All.Any(d => d.Id == id)) continue;   // Befehl hier nicht registriert
                        var mi = new MenuItem { Header = TipOf(id), Tag = id };
                        mi.Click += (_, e) => { e.Handled = true; router.Execute(id); };
                        items.Add(mi);
                    }
                    else
                    {
                        items.Add(new MenuItem { Header = L.T(item.Planned!), IsEnabled = false });
                    }
                }
                var flyout = new MenuFlyout();
                foreach (MenuItem mi in items) flyout.Items.Add(mi);
                string name = L.T(area.Name);
                int n = FeatureBar.Children.Count + 1;
                var badge = new Border
                {
                    Child = new TextBlock { Text = n.ToString(System.Globalization.CultureInfo.InvariantCulture), FontSize = 10 },
                    Padding = new Thickness(4, 0),
                    Margin = new Thickness(6, 0, 0, 0),
                    CornerRadius = new CornerRadius(3),
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsVisible = n <= KeyMap.AreaKeys && _areaDigitsShown,
                };
                badge.Bind(Border.BorderBrushProperty, badge.GetResourceObservable(@"AitriActivePanelBrush"));
                badge.Classes.Add(AreaBadgeClass);
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(new TextBlock { Text = name + ' ' + '▾', VerticalAlignment = VerticalAlignment.Center });
                content.Children.Add(badge);
                var button = new Button { Content = content, Focusable = false, Flyout = flyout, Tag = area.Name };
                AutomationProperties.SetName(button, name);
                ToolTip.SetTip(button, n <= KeyMap.AreaKeys ? name + @" (" + AreaChord(n).Display(Mac) + @")" : name);
                FeatureBar.Children.Add(button);
            }
        }
    }
}
