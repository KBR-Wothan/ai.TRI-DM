using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;

namespace Aitri
{
    /// <summary>
    /// Hauptfenster: Bereichsleiste unter der Titelleiste. Je Funktionsbereich ein Knopf, der ein Menü öffnet: Dateien, Belege, Wissen,
    /// Ziele &amp; Aufgaben, Daten verteilen, Resilienz (Prüfen, Daten sichern). Die Einträge sind vorhandene Befehle der Befehlspalette und laufen
    /// wie Titelleiste und F-Tasten-Leiste über den <see cref="KeyRouter"/> (nicht verfügbar: Grund in der Meldungszeile). Was es noch nicht
    /// gibt, steht ausgegraut mit „kommt noch“ im Menü – es wird nichts dafür ausgeführt. Die Knöpfe nehmen keinen Fokus. Menütexte folgen
    /// Sprache und Tastenbelegung („Befehlsname (Taste)“); nach Sprachwechsel oder geänderter Belegung wird die Leiste neu aufgebaut.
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
                new FeatureItem(null, "Bereinigen, Umbenennen, Kürzen (kommt noch)"), new FeatureItem(null, "Daten sichern (kommt noch)"),
            }),
        };

        KeyRouter? _featureRouter;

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
                var button = new Button { Content = name + ' ' + '▾', Focusable = false, Flyout = flyout, Tag = area.Name };
                AutomationProperties.SetName(button, name);
                ToolTip.SetTip(button, name);
                FeatureBar.Children.Add(button);
            }
        }
    }
}
