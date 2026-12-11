using System;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Hinweise für leere Zustände (B9).</summary>
    [Collection(LanguageCollection.Name)]
    public class EmptyHintTests
    {
        static FileEntry F(string name, bool hidden = false) => new() { Name = name, Kind = EntryKind.File, IsHidden = hidden };

        static DirectoryView Make(params FileEntry[] entries)
        {
            var v = new DirectoryView(StringComparer.OrdinalIgnoreCase);
            v.SetEntries(entries, true);
            return v;
        }

        [Fact]
        public void EmptyHint_EmptyFolder_WithKey()
        {
            L.Init("de");
            Assert.Equal("Dieser Ordner ist leer – F7 legt einen Ordner an.", EmptyHint.ForList(Make(), false, "F7", "Strg+H"));
        }

        [Fact]
        public void EmptyHint_EmptyFolder_WithoutKey()
        {
            L.Init("de");
            Assert.Equal("Dieser Ordner ist leer.", EmptyHint.ForList(Make(), false, null, null));
        }

        [Fact]
        public void EmptyHint_OnlyHiddenEntries()
        {
            L.Init("de");
            var v = Make(F("a", true), F("b", true));
            Assert.Equal("Hier liegen nur versteckte Einträge – Strg+H zeigt sie.", EmptyHint.ForList(v, false, "F7", "Strg+H"));
            Assert.Equal("Hier liegen nur versteckte Einträge.", EmptyHint.ForList(v, false, "F7", null));
            v.ShowHidden = true;
            Assert.Null(EmptyHint.ForList(v, false, "F7", "Strg+H"));
        }

        [Fact]
        public void EmptyHint_FilterHidesAll()
        {
            L.Init("de");
            var v = Make(F("alpha"), F("beta"));
            v.SetFilter("gibtesnicht");
            Assert.Equal("Kein Eintrag passt zum Filter – Esc hebt ihn auf.", EmptyHint.ForList(v, false, "F7", "Strg+H"));
        }

        [Fact]
        public void EmptyHint_Loading_Null()
        {
            L.Init("de");
            Assert.Null(EmptyHint.ForList(Make(), true, "F7", "Strg+H"));
        }

        [Fact]
        public void EmptyHint_HasEntries_Null()
        {
            L.Init("de");
            Assert.Null(EmptyHint.ForList(Make(F("a")), false, "F7", "Strg+H"));
        }

        [Fact]
        public void QuickJumpEmpty_WithAndWithoutKey()
        {
            L.Init("de");
            Assert.Equal("Noch keine Ordner besucht. Hier erscheinen zuletzt besuchte Ordner und Favoriten (Favoriten bearbeiten: Strg+D).", EmptyHint.QuickJumpEmpty("Strg+D"));
            Assert.Equal("Noch keine Ordner besucht. Hier erscheinen zuletzt besuchte Ordner und Favoriten.", EmptyHint.QuickJumpEmpty(null));
        }
    }
}
