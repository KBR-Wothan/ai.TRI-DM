using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;

namespace Aitri
{
    /// <summary>
    /// Hauptfenster: Funktionsleiste unter der Titelleiste. Sichtbare Einstiege in die Funktionen aus „Daten aus Belegen“ (Belegeingang,
    /// Aufgaben, Übersichten, Bestand, Kontoumsätze), die sonst nur die Befehlspalette findet. Jeder Knopf führt seinen Befehl (im Tag)
    /// wie Titelleiste und F-Tasten-Leiste über den <see cref="KeyRouter"/> aus; ist er nicht verfügbar, steht der Grund in der Meldungszeile.
    /// Die Knöpfe nehmen keinen Fokus (die Tastatur bleibt im Panel). Tooltips „Befehlsname (Taste)“ folgen Sprache und Tastenbelegung.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>Befehle der Funktionsleiste in ihrer Reihenfolge.</summary>
        public static readonly string[] FeatureCommands = { "inbox.open", "tasks.open", "overview.open", "bestand.open", "payments.open" };

        Button[] FeatureButtons => FeatureBar.Children.OfType<Button>().ToArray();

        void InitFeatureBar(KeyRouter router)
        {
            foreach (Button b in FeatureButtons)
                if (b.Tag is string id) b.Click += (_, e) => { e.Handled = true; router.Execute(id); };
            RefreshFeatureBar();
        }

        /// <summary>Tooltips und Namen für Bildschirmleser; nach Sprachwechsel und geänderter Belegung neu.</summary>
        void RefreshFeatureBar()
        {
            if (_rt == null) return;
            foreach (Button b in FeatureButtons)
            {
                if (b.Tag is not string id) continue;
                string tip = TipOf(id);
                ToolTip.SetTip(b, tip);
                AutomationProperties.SetName(b, tip);
            }
        }
    }
}
