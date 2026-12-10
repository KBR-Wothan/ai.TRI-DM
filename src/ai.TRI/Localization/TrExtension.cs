using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Markup.Xaml;

namespace Aitri
{
    /// <summary>
    /// Übersetzter Text in XAML: <c>{l:Tr 'Text'}</c> mit <c>xmlns:l="using:Aitri"</c>. Der Schlüssel ist der deutsche Text
    /// (wie bei <see cref="L.T"/>); tools\lang.ps1 sammelt ihn aus den .axaml-Dateien. Übersetzt wird beim Laden; nach dem Umschalten der
    /// Sprache setzt <see cref="Retranslate"/> alle noch lebenden Texte neu.
    /// </summary>
    public sealed class TrExtension : MarkupExtension
    {
        /// <summary>Ein gesetzter Text: Ziel (schwach gehalten – geschlossene Fenster dürfen verschwinden), Eigenschaft, Schlüssel, gezeigter Text.</summary>
        sealed class Entry(AvaloniaObject target, AvaloniaProperty property, string key, string shown)
        {
            public readonly WeakReference<AvaloniaObject> Target = new(target);
            public readonly AvaloniaProperty Property = property;
            public readonly string Key = key;
            public string Shown = shown;
        }

        // nur auf dem UI-Thread (XAML wird dort geladen)
        static readonly List<Entry> Live = new();
        static int _pruneAt = 256;

        public TrExtension(string text) { Text = text; }

        public string Text { get; }

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            string text = L.T(Text);
            // nur Eigenschaften von Steuerelementen lassen sich später neu setzen (Setter in Stilen u. Ä. bleiben, wie sie sind)
            if (serviceProvider.GetService(typeof(IProvideValueTarget)) is IProvideValueTarget { TargetObject: AvaloniaObject o, TargetProperty: AvaloniaProperty p })
                Remember(new Entry(o, p, Text, text));
            return text;
        }

        /// <summary>
        /// Nach <see cref="L.Init"/>: setzt jeden noch gezeigten <c>{l:Tr}</c>-Text in der neuen Sprache. Was das Programm inzwischen selbst
        /// gesetzt hat (die Eigenschaft zeigt nicht mehr den Text von damals), bleibt unberührt. UI-Thread.
        /// </summary>
        public static void Retranslate()
        {
            Prune();
            foreach (Entry e in Live)
            {
                if (!e.Target.TryGetTarget(out AvaloniaObject? o) || !Equals(o.GetValue(e.Property), e.Shown)) continue;
                string text = L.T(e.Key);
                o.SetValue(e.Property, text);
                e.Shown = text;
            }
        }

        static void Remember(Entry e)
        {
            Live.Add(e);
            if (Live.Count < _pruneAt) return;
            Prune();
            _pruneAt = Math.Max(256, Live.Count * 2);   // erst wieder aufräumen, wenn sich die Zahl verdoppelt hat
        }

        static void Prune() => Live.RemoveAll(e => !e.Target.TryGetTarget(out _));
    }
}
