using System;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Zerlegen von Archivnamen nach dem Schema „Absender - Betreff - Datum“ (Belegeingang-Konzept 5.5).</summary>
    public class SchemaNameParserTests
    {
        const string Template = "{Absender} - {Betreff} - {Datum:yyMMdd}";

        [Theory]
        [InlineData("FA Musterstadt - Bescheid Grundsteuerwert Hauptfeststellung 1.1.2022 - 231013", "FA Musterstadt", "Bescheid Grundsteuerwert Hauptfeststellung 1.1.2022", 2023, 10, 13)]
        [InlineData("Stadtwerke Musterstadt - Vertragsbestätigung Strom (SW0012345678) - 250330", "Stadtwerke Musterstadt", "Vertragsbestätigung Strom (SW0012345678)", 2025, 3, 30)]
        [InlineData("Schornsteinfeger Muster - RE 123-4567 - Gartenhaus - 240923", "Schornsteinfeger Muster", "RE 123-4567 - Gartenhaus", 2024, 9, 23)]
        [InlineData("Musterversicherung - Beitragsrückerstattung für das Jahr 2025 - 260721", "Musterversicherung", "Beitragsrückerstattung für das Jahr 2025", 2026, 7, 21)]
        public void Parse_SpecExamples(string name, string sender, string subject, int y, int m, int d)
        {
            var r = SchemaNameParser.Parse(name, Template);
            Assert.Equal((sender, subject, (DateOnly?)new DateOnly(y, m, d), false), (r.Sender, r.Subject, r.Date, r.YearOnly));
        }

        [Fact]
        public void Parse_YearOnly()
        {
            var r = SchemaNameParser.Parse("Notar Beispiel - Kaufvertrag - 2008", Template);
            Assert.Equal(("Notar Beispiel", "Kaufvertrag", (DateOnly?)new DateOnly(2008, 1, 1), true), (r.Sender, r.Subject, r.Date, r.YearOnly));
        }

        [Fact]
        public void Parse_EightDigitDate_IsFullDate()
        {
            var r = SchemaNameParser.Parse("Notar Beispiel - Kaufvertrag - 20080315", Template);
            Assert.Equal(((DateOnly?)new DateOnly(2008, 3, 15), false), (r.Date, r.YearOnly));
        }

        [Fact]
        public void Parse_NoDate()
        {
            var r = SchemaNameParser.Parse("Notar Beispiel - Vollmacht - Entwurf", Template);
            Assert.Equal(("Notar Beispiel", "Vollmacht - Entwurf", (DateOnly?)null, false), (r.Sender, r.Subject, r.Date, r.YearOnly));
            var two = SchemaNameParser.Parse("Notar Beispiel - Vollmacht 2008", Template);
            Assert.Equal(("Notar Beispiel", "Vollmacht 2008", (DateOnly?)null), (two.Sender, two.Subject, two.Date));
        }

        [Fact]
        public void Parse_ImpossibleDate_StaysInSubject()
        {
            var r = SchemaNameParser.Parse("Notar Beispiel - Vertrag - 241399", Template);
            Assert.Equal(("Vertrag - 241399", (DateOnly?)null), (r.Subject, r.Date));
        }

        [Fact]
        public void Parse_SenderAndDateOnly_NoSubject()
        {
            var r = SchemaNameParser.Parse("Notar Beispiel - 240101", Template);
            Assert.Equal(("Notar Beispiel", (string?)null, (DateOnly?)new DateOnly(2024, 1, 1)), (r.Sender, r.Subject, r.Date));
        }

        [Fact]
        public void Parse_NoSeparator_NothingRecognised()
        {
            var r = SchemaNameParser.Parse("Urlaubsfoto 2019", Template);
            Assert.Equal(((string?)null, (string?)null, (DateOnly?)null, false), (r.Sender, r.Subject, r.Date, r.YearOnly));
        }

        [Fact]
        public void Parse_SeparatorFromTemplate()
        {
            var r = SchemaNameParser.Parse("Notar Beispiel_Kaufvertrag - Haus_240101", "{Absender}_{Betreff}_{Datum:yyMMdd}");
            Assert.Equal(("Notar Beispiel", "Kaufvertrag - Haus", (DateOnly?)new DateOnly(2024, 1, 1)), (r.Sender, r.Subject, r.Date));
            // eine Vorlage ohne zwei Bausteine: die Vorgabe „ - “
            var d = SchemaNameParser.Parse("A - B - 240101", "{Absender}");
            Assert.Equal(("A", "B"), (d.Sender, d.Subject));
        }

        [Theory]
        [InlineData("Schornsteinfeger Muster - RE 1 - 240923.pdf", "Schornsteinfeger Muster - RE 1 - 240923")]
        [InlineData("FA Musterstadt - Bescheid 1.1.2022 - 231013", "FA Musterstadt - Bescheid 1.1.2022 - 231013")]
        [InlineData("Brief.docx", "Brief")]
        public void StripExtension_OnlyRealExtensions(string file, string expected) => Assert.Equal(expected, SchemaNameParser.StripExtension(file));
    }
}
