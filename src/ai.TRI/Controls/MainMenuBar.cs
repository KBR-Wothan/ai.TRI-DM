using System;
using Avalonia.Controls;

namespace Aitri.Controls
{
    /// <summary>
    /// Die Menüleiste des Hauptfensters: ein <see cref="Menu"/> (gleiches Aussehen), das sich nur öffnet, wenn es darf. Avalonia öffnet die
    /// Hauptmenüleiste beim Loslassen von Alt – auch wenn sie gesperrt ist (ein Dialog im Hauptfenster ist offen: Alt und die Zugriffstasten
    /// gehören ihm) und auch nach einer Taste mit Alt, die ein Befehl verbraucht hat (Alt+←, Alt+1 …). Beides verhindern
    /// <see cref="Control.IsEffectivelyEnabled"/> und <see cref="CanOpen"/>.
    /// </summary>
    public sealed class MainMenuBar : Menu
    {
        protected override Type StyleKeyOverride => typeof(Menu);

        /// <summary>false: jetzt nicht öffnen (vom Hauptfenster gesetzt); null: immer.</summary>
        public Func<bool>? CanOpen { get; set; }

        public override void Open()
        {
            if (!IsEffectivelyEnabled || CanOpen?.Invoke() == false) return;
            base.Open();
        }
    }
}
