using System.Runtime.Versioning;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Zeichenreparatur für Namen (<see cref="NameRepair"/>, aus dem ArchiveManager): unzulässige Zeichen werden ersetzt, Steuerzeichen und
    /// Mac-Ersatzzeichen behandelt, NFC, Ränder, Gerätenamen; <see cref="ContentNamer.RepairAndValidate"/> meldet die Ersetzung und kürzt nie.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class NameRepairTests
    {
        static readonly IFileSystem Fs = TestPlatform.Windows().Fs;

        public NameRepairTests() => L.Init("de");

        [Theory]
        [InlineData(':', '-')]
        [InlineData('|', '-')]
        [InlineData('/', '-')]
        [InlineData('\\', '-')]
        [InlineData('"', '\'')]
        [InlineData('*', '_')]
        [InlineData('?', '_')]
        [InlineData('<', '(')]
        [InlineData('>', ')')]
        public void Repair_MapsEachForbiddenChar(char bad, char expected)
        {
            Assert.Equal($"a{expected}b.txt", NameRepair.Repair($"a{bad}b.txt", false));
        }

        [Fact]
        public void Repair_ControlChars_Removed()
        {
            Assert.Equal("ab.txt", NameRepair.Repair("a\u0001b\u007F.txt", false));
            Assert.Equal("ab.txt", NameRepair.Repair("a\tb\r\n.txt", false));
        }

        [Fact]
        public void Repair_PrivateUseChars_Mapped()
        {
            Assert.Equal("a-b", NameRepair.Repair("a\uF022b".Replace('\uF022', '\uF022'), false).Replace(':', '-'));   // U+F022 = „:“ → „-“
            Assert.Equal("a-b", NameRepair.Repair("a\uF022b", false));
            Assert.Equal("a_b", NameRepair.Repair("a\uF0FFb", false));      // unbekannt → „_“
            Assert.Equal("ab", NameRepair.Repair("a\uF001b", false));       // Steuerzeichen-Bereich → entfernt
        }

        [Fact]
        public void Repair_TrailingDotsAndSpaces_Removed()
        {
            Assert.Equal("Bericht", NameRepair.Repair("  Bericht. . ", false));
            Assert.Equal("Bericht.txt", NameRepair.Repair(" Bericht.txt", false));
        }

        [Theory]
        [InlineData("CON.txt", "CON_.txt")]
        [InlineData("nul", "nul_")]
        [InlineData("Lpt3.tar.gz", "Lpt3_.tar.gz")]
        [InlineData("COM1 .txt", "COM1_.txt")]
        [InlineData("CONSOLE.txt", "CONSOLE.txt")]
        public void Repair_Reserved(string name, string expected)
        {
            Assert.Equal(expected, NameRepair.Repair(name, false));
        }

        [Fact]
        public void Repair_ReservedSuperscript()
        {
            Assert.Equal("COM¹_.txt", NameRepair.Repair("COM¹.txt", false));
            Assert.Equal("lpt³_", NameRepair.Repair("lpt³", false));
            Assert.True(NameRepair.IsReserved("COM²"));
            Assert.False(NameRepair.IsReserved("COM10"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("...")]
        [InlineData("\u0001")]
        public void Repair_Empty_Unbenannt(string name)
        {
            Assert.Equal("unbenannt", NameRepair.Repair(name, false));
        }

        [Fact]
        public void Repair_Nfd_ToNfc()
        {
            string nfd = "März.txt";
            Assert.Equal("März.txt", NameRepair.Repair(nfd, false));
        }

        [Fact]
        public void Repair_Dir_TildeDollar()
        {
            Assert.Equal("Entwurf", NameRepair.Repair("~$Entwurf", true));
            Assert.Equal("~$Entwurf.docx", NameRepair.Repair("~$Entwurf.docx", false));
        }

        [Fact]
        public void Repair_Vti()
        {
            Assert.Equal("a-vti-b", NameRepair.Repair("a_vti_b", false));
            Assert.Equal("-vti-cnf", NameRepair.Repair("_VTI_cnf", true));
        }

        [Fact]
        public void RepairAndValidate_InvalidChars_Repaired_Flagged()
        {
            var p = new NamingProfile();
            RenameState s = ContentNamer.RepairAndValidate("FA Musterstadt - Rechnung 12:30 <Kopie> - 231013.pdf", p, Fs,
                out string repaired, out bool replaced, out string? message);
            Assert.Equal(RenameState.Ok, s);
            Assert.Equal("FA Musterstadt - Rechnung 12-30 (Kopie) - 231013.pdf", repaired);
            Assert.True(replaced);
            Assert.Null(message);

            s = ContentNamer.RepairAndValidate("FA Musterstadt - Rechnung - 231013.pdf", p, Fs, out repaired, out replaced, out message);
            Assert.Equal((RenameState.Ok, "FA Musterstadt - Rechnung - 231013.pdf", false), (s, repaired, replaced));
            Assert.Null(message);
        }

        [Fact]
        public void RepairAndValidate_TooLong_Invalid_NotShortened()
        {
            var p = new NamingProfile { MaxNameLength = 40 };
            string name = new string('a', 41) + ":.pdf";
            RenameState s = ContentNamer.RepairAndValidate(name, p, Fs, out string repaired, out bool replaced, out string? message);
            Assert.Equal(RenameState.Invalid, s);
            Assert.Equal(new string('a', 41) + "-.pdf", repaired);
            Assert.True(replaced);
            Assert.Equal("Name zu lang: 46 Zeichen, höchstens 40", message);
        }
    }
}
