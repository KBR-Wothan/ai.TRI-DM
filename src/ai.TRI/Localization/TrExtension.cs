using System;
using Avalonia.Markup.Xaml;

namespace Aitri
{
    /// <summary>
    /// Übersetzter Text in XAML: <c>{l:Tr 'Text'}</c> mit <c>xmlns:l="using:Aitri"</c>. Der Schlüssel ist der deutsche Text
    /// (wie bei <see cref="L.T"/>); tools\lang.ps1 sammelt ihn aus den .axaml-Dateien. Übersetzt wird beim Laden des Fensters.
    /// </summary>
    public sealed class TrExtension : MarkupExtension
    {
        public TrExtension(string text) { Text = text; }

        public string Text { get; }

        public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
    }
}
