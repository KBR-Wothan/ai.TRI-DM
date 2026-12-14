using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;

namespace Aitri
{
    /// <summary>
    /// Hauptfenster, vierter Teil: die eigene Titelleiste – Programmzeichen und Titel (Zieh-Fläche), Palettenfeld (B1) mit der geltenden Taste
    /// von <c>app.palette</c>, Zahnrad (<c>app.settings</c>) und Info (<c>app.info</c>) links neben den Fensterknöpfen (A1). Klicks führen die
    /// Befehle wie die F-Tasten-Leiste über den <see cref="KeyRouter"/> und damit den <see cref="CommandRunner"/> aus (nicht verfügbar: Grund in
    /// der Meldungszeile). Tastentexte und Tooltips folgen der Tastenbelegung und der Sprache. UI-Thread.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>
        /// Breite der Fensterknöpfe Minimieren, Maximieren, Schließen, die Avalonia rechts über die Titelleiste zeichnet (Vorlage des Fluent-Themas:
        /// 3 × 45 px, dazwischen 2 px). Zahnrad und Info halten davon <see cref="CaptionGap"/> Abstand; der Test vergleicht mit der Vorlage.
        /// </summary>
        public const double CaptionButtonsWidth = 139;

        /// <summary>Abstand der eigenen Knöpfe zu den Fensterknöpfen.</summary>
        public const double CaptionGap = 8;

        /// <summary>Schmaler als das, und das Palettenfeld wird ausgeblendet (Titel und Knöpfe haben Vorrang).</summary>
        public const double PaletteFieldMinWindowWidth = 760;

        const string PaletteCommand = "app.palette";
        const string SettingsCommand = "app.settings";
        const string InfoCommand = "app.info";

        /// <summary>Ohne Laufzeit (Designer): nur Lage und Zeichen.</summary>
        void InitTitleBarLayout()
        {
            TitleGrid.Margin = new Thickness(0, 0, CaptionButtonsWidth + CaptionGap, 0);
            UpdatePaletteFieldVisibility();
        }

        void InitTitleBar(KeyRouter router)
        {
            PaletteField.Click += () => router.Execute(PaletteCommand);
            SettingsButton.Click += () => router.Execute(SettingsCommand);
            InfoButton.Click += () => router.Execute(InfoCommand);
            InitFeatureBar(router);
            InitSearchBox();
            RefreshTitleBar();
        }

        /// <summary>Palettenfeld nur, solange das Fenster mindestens <see cref="PaletteFieldMinWindowWidth"/> breit ist.</summary>
        void UpdatePaletteFieldVisibility()
        {
            if (PaletteField is null) return;   // Größe schon vor dem Laden des XAML gesetzt
            PaletteField.IsVisible = ClientSize.Width >= PaletteFieldMinWindowWidth;
        }

        /// <summary>
        /// Tastentext im Palettenfeld und Tooltips „Name (Taste)“ nach der geltenden Belegung; ohne Taste nur der Name. Derselbe Text ist der
        /// Name für Bildschirmleser (<see cref="AutomationProperties"/>); nach Sprachwechsel und geänderter Belegung neu.
        /// </summary>
        void RefreshTitleBar()
        {
            if (_rt == null) return;
            string? paletteKey = KeyDisplay.First(Keys, PaletteCommand);
            PaletteKeyText.Text = paletteKey ?? "";
            PaletteKeyText.IsVisible = paletteKey != null;
            foreach ((Control c, string id) in new (Control, string)[] { (PaletteField, PaletteCommand), (SettingsButton, SettingsCommand), (InfoButton, InfoCommand) })
            {
                string tip = TipOf(id);
                ToolTip.SetTip(c, tip);
                AutomationProperties.SetName(c, tip);
            }
            RefreshFeatureBar();
        }

        string TipOf(string id)
        {
            string name = _rt!.Commands.All.FirstOrDefault(d => d.Id == id) is { } def ? L.T(def.Name) : id;
            return KeyDisplay.First(Keys, id) is { } key ? name + @" (" + key + @")" : name;
        }
    }
}
