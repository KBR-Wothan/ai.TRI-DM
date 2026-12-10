using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary><see cref="TextFieldKeys.BelongsToTextField"/>: welche Tasten ein Textfeld (Befehlszeile) für sich behält.</summary>
    public class TextFieldKeysTests
    {
        [Theory]
        // Strg bzw. Cmd allein
        [InlineData("Ctrl+C")]
        [InlineData("Ctrl+V")]
        [InlineData("Ctrl+X")]
        [InlineData("Ctrl+A")]
        [InlineData("Ctrl+Z")]
        [InlineData("Ctrl+Y")]
        [InlineData("Ctrl+Left")]
        [InlineData("Ctrl+Right")]
        [InlineData("Ctrl+Up")]
        [InlineData("Ctrl+Down")]
        [InlineData("Ctrl+Home")]
        [InlineData("Ctrl+End")]
        [InlineData("Ctrl+Back")]
        [InlineData("Ctrl+Delete")]
        [InlineData("Meta+C")]
        [InlineData("Meta+Back")]
        [InlineData("Meta+Left")]
        [InlineData("Meta+Right")]
        [InlineData("Meta+Up")]
        [InlineData("Meta+Down")]
        [InlineData("Meta+Home")]
        [InlineData("Meta+End")]
        // Strg bzw. Cmd mit Umschalt
        [InlineData("Ctrl+Shift+Right")]
        [InlineData("Ctrl+Shift+Left")]
        [InlineData("Ctrl+Shift+Up")]
        [InlineData("Ctrl+Shift+Down")]
        [InlineData("Ctrl+Shift+Home")]
        [InlineData("Ctrl+Shift+End")]
        [InlineData("Ctrl+Shift+Z")]
        [InlineData("Meta+Shift+Left")]
        [InlineData("Meta+Shift+Right")]
        [InlineData("Meta+Shift+Up")]
        [InlineData("Meta+Shift+Down")]
        [InlineData("Meta+Shift+Home")]
        [InlineData("Meta+Shift+End")]
        [InlineData("Meta+Shift+Z")]
        // Alt (Mac: Wortsprung), auch markierend
        [InlineData("Alt+Left")]
        [InlineData("Alt+Right")]
        [InlineData("Alt+Shift+Left")]
        [InlineData("Alt+Shift+Right")]
        // ohne Strg/Alt/Cmd
        [InlineData("Home")]
        [InlineData("End")]
        [InlineData("Back")]
        [InlineData("Delete")]
        [InlineData("Shift+Left")]
        [InlineData("Shift+Home")]
        [InlineData("Shift+End")]
        [InlineData("Enter")]
        [InlineData("Tab")]
        [InlineData("Space")]
        [InlineData("A")]
        [InlineData("Shift+A")]
        public void TextFieldKeys_EditingChords_True(string chord)
            => Assert.True(TextFieldKeys.BelongsToTextField(KeyChord.Parse(chord)), chord);

        [Theory]
        [InlineData("F5")]
        [InlineData("F1")]
        [InlineData("F12")]
        [InlineData("Shift+F8")]
        [InlineData("Ctrl+F3")]
        [InlineData("Alt+F1")]
        [InlineData("Ctrl+P")]
        [InlineData("Ctrl+Q")]
        [InlineData("Ctrl+Shift+A")]
        [InlineData("Ctrl+Shift+C")]
        [InlineData("Ctrl+Enter")]
        [InlineData("Ctrl+Shift+Enter")]
        [InlineData("Ctrl+Tab")]
        [InlineData("Alt+D1")]
        [InlineData("Alt+Up")]
        [InlineData("Alt+Down")]
        [InlineData("Alt+Home")]
        [InlineData("Meta+Shift+P")]
        [InlineData("Meta+Shift+Back")]
        [InlineData("Ctrl+Alt+Left")]
        [InlineData("Meta+Alt+Right")]
        [InlineData("Meta+Alt+Back")]
        public void TextFieldKeys_FKeysAndCommandChords_False(string chord)
            => Assert.False(TextFieldKeys.BelongsToTextField(KeyChord.Parse(chord)), chord);

        [Fact]
        public void TextFieldKeys_FKeysBeyond12_False()
        {
            // F13–F24 kennt das Dateiformat nicht; die Prüfung erkennt sie trotzdem als F-Tasten
            Assert.False(TextFieldKeys.BelongsToTextField(new KeyChord(Mods.None, "F13")));
            Assert.False(TextFieldKeys.BelongsToTextField(new KeyChord(Mods.Shift, "F24")));
            Assert.True(TextFieldKeys.BelongsToTextField(new KeyChord(Mods.None, "F")));
            Assert.True(TextFieldKeys.IsFunctionKey("F24"));
            Assert.False(TextFieldKeys.IsFunctionKey("F25"));
            Assert.False(TextFieldKeys.IsFunctionKey("F0"));
        }
    }
}
