using System;
using System.Globalization;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Text der Filterzeile über der Liste (B5).</summary>
    [Collection(LanguageCollection.Name)]
    public sealed class FilterLineTests : IDisposable
    {
        static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

        public FilterLineTests() => L.Init("de");

        public void Dispose() => L.Init("de");   // auch wenn ein Test nach dem Umstellen auf Englisch scheitert

        static FileEntry F(string name, long size = 0) => new() { Name = name, Kind = EntryKind.File, Size = size };

        static DirectoryView Make(params FileEntry[] entries)
        {
            var v = new DirectoryView(StringComparer.OrdinalIgnoreCase);
            v.SetEntries(entries, true);
            return v;
        }

        [Fact]
        public void FilterLine_NoFilter_Null()
        {
            L.Init("de");
            Assert.Null(FilterLine.Text(Make(F("a"), F("b")), De));
        }

        [Fact]
        public void FilterLine_Text_ShowsFilterShownTotal()
        {
            L.Init("de");
            var names = new[] { "prosa.txt", "Projekt.doc", "a", "b", "c", "d", "e", "f", "g", "h", "i" };
            var v = Make(names.Select(n => F(n)).ToArray());
            v.SetFilter("pro");
            Assert.Equal("pro · 2 von 11 sichtbar", FilterLine.Text(v, De));
        }

        [Fact]
        public void FilterLine_LargeNumbers_GroupedByCulture()
        {
            L.Init("de");
            var v = Make(Enumerable.Range(0, 100_000).Select(i => F("datei" + i)).ToArray());
            v.SetFilter("gibtesnicht");
            Assert.Equal("gibtesnicht · 0 von 100.000 sichtbar", FilterLine.Text(v, De));
        }

        [Fact]
        public void FilterLine_CriteriaAndText_Joined()
        {
            L.Init("de");
            var v = Make(F("re1.pdf", 10), F("re2.txt", 10), F("x.pdf", 10));
            v.SetFilter("re");
            var c = new FilterCriteria(new[] { "pdf" }, null, null, null, null, null, null);
            v.SetCriteria(c);
            Assert.Equal("re, " + c.Describe(De) + " · 1 von 3 sichtbar", FilterLine.Text(v, De));
        }

        [Fact]
        public void FilterLine_CriteriaOnly_ShowsDescription()
        {
            L.Init("de");
            var v = Make(F("a.pdf"), F("b.txt"));
            var c = new FilterCriteria(new[] { "pdf" }, null, null, null, null, null, null);
            v.SetCriteria(c);
            Assert.Equal("*.pdf · 1 von 2 sichtbar", FilterLine.Text(v, De));
        }

        /// <summary>Kriterien ohne Beschreibung (keine Bedingung): die Zeile beginnt nicht mit „ · “, sondern nennt „Filter“.</summary>
        [Fact]
        public void FilterLine_EmptyCriteriaDescription_SaysFilter()
        {
            L.Init("de");
            var v = Make(F("a.pdf"), F("b.txt"));
            var c = new FilterCriteria(null, null, null, null, null, null, null);
            Assert.Equal("", c.Describe(De));
            v.SetCriteria(c);
            Assert.Equal("Filter · 2 von 2 sichtbar", FilterLine.Text(v, De));
            Assert.Equal("Filter", FilterLine.Parts(v, De)!.Value.Filter);
            L.Init("en");
            Assert.Equal("Filter · 2 of 2 visible", FilterLine.Text(v, De));
            L.Init("de");
        }

        /// <summary>Die Oberfläche zeigt Filter und Zahlen getrennt (nur der Filter wird gekürzt).</summary>
        [Fact]
        public void FilterLine_Parts_FilterAndCountSeparate()
        {
            L.Init("de");
            var v = Make(Enumerable.Range(0, 12_000).Select(i => F("datei" + i)).ToArray());
            Assert.Null(FilterLine.Parts(v, De));
            v.SetFilter("datei1");
            var parts = FilterLine.Parts(v, De);
            Assert.NotNull(parts);
            Assert.Equal("datei1", parts!.Value.Filter);
            Assert.Equal(v.ShownCount.ToString("N0", De) + " von 12.000 sichtbar", parts.Value.Count);
            L.Init("en");
            Assert.Equal(v.ShownCount.ToString("N0", De) + " of 12.000 visible", FilterLine.Parts(v, De)!.Value.Count);
            L.Init("de");
        }
    }
}
