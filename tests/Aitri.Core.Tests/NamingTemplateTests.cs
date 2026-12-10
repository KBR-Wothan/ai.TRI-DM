using System;
using System.Collections.Generic;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Vorlage der Benennung (<see cref="NamingTemplate"/>), gemeinsam für „Namen aus dem Inhalt“ und den Belegeingang: Bausteine
    /// {Absender} {Betreff} {Datum:Format} {Person} {Objekt} {Nummer}; ein fehlender Baustein fällt samt Trennzeichen weg und wird genannt.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class NamingTemplateTests
    {
        const string Default = "{Absender} - {Betreff} - {Datum:yyMMdd}";

        public NamingTemplateTests() => L.Init("de");

        static readonly IReadOnlyDictionary<string, Certainty> High = new Dictionary<string, Certainty>
        {
            ["absender"] = Certainty.High, ["betreff"] = Certainty.High, ["datum"] = Certainty.High,
            ["person"] = Certainty.High, ["objekt"] = Certainty.High, ["nummer"] = Certainty.High,
        };

        static NamingFields Fields(string? sender = "FA Musterstadt", string? subject = "Bescheid Grundsteuerwert", string? date = "2023-10-13",
            string precision = "full", string? person = "MM", string? obj = "Wohnhaus", string? number = "123/456")
            => new(sender, null, subject, date, precision, person, obj, number, High, "Briefkopf");

        [Fact]
        public void Render_AllFields()
        {
            Assert.Equal("FA Musterstadt - Bescheid Grundsteuerwert - 231013", NamingTemplate.Render(Default, Fields(), out var missing));
            Assert.Empty(missing);

            // alle Bausteine, anderes Datumsformat, Text um die Bausteine bleibt
            string all = NamingTemplate.Render("{Datum:yyyy-MM-dd} {Absender} - {Betreff} - {Person} - {Objekt} ({Nummer})", Fields(), out missing);
            Assert.Equal("2023-10-13 FA Musterstadt - Bescheid Grundsteuerwert - MM - Wohnhaus (123/456)", all);
            Assert.Empty(missing);

            // {Datum} ohne Format: yyMMdd; Namen der Bausteine ohne Beachtung der Groß-/Kleinschreibung; {{ }} sind Klammern
            Assert.Equal("231013 FA Musterstadt {x}", NamingTemplate.Render("{datum} {ABSENDER} {{x}}", Fields(), out missing));
            Assert.Empty(missing);
        }

        [Fact]
        public void Render_MissingDate_DropsPartAndSeparator()
        {
            NamingFields noDate = Fields(date: null, precision: "unknown");
            Assert.Equal("FA Musterstadt - Bescheid Grundsteuerwert", NamingTemplate.Render(Default, noDate, out var missing));
            Assert.Equal(new[] { "Datum" }, missing);

            // vorn fehlt etwas: das Trennzeichen danach fällt weg; in der Mitte: eines der beiden
            Assert.Equal("Bescheid Grundsteuerwert - 231013", NamingTemplate.Render(Default, Fields(sender: null), out missing));
            Assert.Equal(new[] { "Absender" }, missing);
            Assert.Equal("FA Musterstadt - 231013", NamingTemplate.Render(Default, Fields(subject: " "), out missing));
            Assert.Equal(new[] { "Betreff" }, missing);

            // ein Baustein in Klammern fällt mit seinen Klammern weg
            const string Numbered = "{Absender} - {Betreff} ({Nummer}) - {Datum:yyMMdd}";
            Assert.Equal("FA Musterstadt - Bescheid Grundsteuerwert (123/456) - 231013", NamingTemplate.Render(Numbered, Fields(), out missing));
            Assert.Equal("FA Musterstadt - Bescheid Grundsteuerwert - 231013", NamingTemplate.Render(Numbered, Fields(number: null), out missing));
            Assert.Equal(new[] { "Nummer" }, missing);

            // alles fehlt: leer, alle genannt (in der Reihenfolge der Vorlage)
            Assert.Equal("", NamingTemplate.Render(Default, Fields(null, null, null, "unknown"), out missing));
            Assert.Equal(new[] { "Absender", "Betreff", "Datum" }, missing);
        }

        [Fact]
        public void Render_YearOnly()
        {
            // nur das Jahr erkennbar: nur das Jahr, gleich welches Format
            NamingFields year = Fields(date: "2008", precision: "year");
            Assert.Equal("FA Musterstadt - Bescheid Grundsteuerwert - 2008", NamingTemplate.Render(Default, year, out var missing));
            Assert.Empty(missing);
            Assert.Equal("2008 FA Musterstadt", NamingTemplate.Render("{Datum:dd.MM.yyyy} {Absender}", year, out missing));
        }

        [Fact]
        public void Check_BadTemplate_Message()
        {
            Assert.Null(NamingTemplate.Check(Default));
            Assert.Null(NamingTemplate.Check("Scan {Datum:yyyy-MM-dd} {{Kopie}}"));
            Assert.Equal("Unbekannter Baustein: {Firma}", NamingTemplate.Check("{Firma} - {Betreff}"));
            Assert.Equal("Baustein ohne „}“: {Betreff", NamingTemplate.Check("{Absender} - {Betreff"));
            Assert.Equal("Unbekannter Baustein: {Betreff:yy}", NamingTemplate.Check("{Betreff:yy}"));
            Assert.StartsWith("Ungültiges Datumsformat", NamingTemplate.Check("{Datum:}"));
            Assert.StartsWith("Ungültiges Datumsformat", NamingTemplate.Check("{Datum:Q}"));
            Assert.Throws<FormatException>(() => NamingTemplate.Render("{Firma}", Fields(), out _));
        }
    }
}
