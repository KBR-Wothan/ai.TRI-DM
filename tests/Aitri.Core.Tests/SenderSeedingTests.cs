using System.Linq;
using Xunit;
using static Aitri.Core.Tests.TestArchive;

namespace Aitri.Core.Tests
{
    /// <summary>Erstbefüllung der Absenderliste aus dem Archiv (Konzept 5.6): Schreibweisen gruppieren, nichts umbenennen.</summary>
    public class SenderSeedingTests
    {
        static ArchiveIndex Index(params (string Name, int Count)[] senders)
        {
            int n = 0;
            return Build(senders.SelectMany(s => Enumerable.Range(0, s.Count).Select(_ => ("Ordner", s.Name + " - Brief " + (n++) + " - 240101.pdf", (System.DateTime?)null))));
        }

        [Fact]
        public void Seeding_GroupsSimilar()
        {
            var groups = SenderSeeding.Groups(Index(("Notar Beispiel", 5), ("Notar Beispiell", 1), ("Fianzamt Musterdorf", 1), ("Finanzamt Musterdorf", 3)));

            Assert.Equal(2, groups.Count);
            SenderGroup notar = Assert.Single(groups, g => g.Suggested == "Notar Beispiel");
            Assert.Equal(new[] { ("Notar Beispiel", 5), ("Notar Beispiell", 1) }, notar.Spellings.ToArray());
            SenderGroup fa = Assert.Single(groups, g => g.Suggested == "Finanzamt Musterdorf");   // die häufigste Schreibweise
            Assert.Equal(new[] { ("Finanzamt Musterdorf", 3), ("Fianzamt Musterdorf", 1) }, fa.Spellings.ToArray());
            // die größte Gruppe zuerst
            Assert.Equal("Notar Beispiel", groups[0].Suggested);
        }

        [Fact]
        public void Seeding_DifferentPlaces_NotGrouped()
        {
            var groups = SenderSeeding.Groups(Index(("FA Musterstadt", 2), ("FA Musterdorf", 2)));
            Assert.Equal(2, groups.Count);
            Assert.All(groups, g => Assert.Single(g.Spellings));
        }

        [Fact]
        public void Seeding_CaseAndAccents_SameGroup()
        {
            var groups = SenderSeeding.Groups(Index(("Café Müller", 2), ("CAFE MULLER", 1), ("cafe müller", 1)));
            SenderGroup g = Assert.Single(groups);
            Assert.Equal("Café Müller", g.Suggested);
            Assert.Equal(4, g.Spellings.Sum(s => s.Count));
            Assert.Equal(3, g.Spellings.Count);
        }

        [Fact]
        public void Seeding_Distance_OneBelowTen_TwoFromTen()
        {
            // „Bankhaus“ (key 8 Zeichen): ein Fehler ja, zwei nein
            Assert.Single(SenderSeeding.Groups(Index(("Bankhaus", 3), ("Bankhous", 1))));
            Assert.Equal(2, SenderSeeding.Groups(Index(("Bankhaus", 3), ("Bonkhous", 1))).Count);
            // „Musterversicherung“ (≥ 10 Zeichen): zwei Fehler ja, vier nein
            Assert.Single(SenderSeeding.Groups(Index(("Musterversicherung", 3), ("Mustreversicherng", 1))));
            Assert.Equal(2, SenderSeeding.Groups(Index(("Musterversicherung", 3), ("Mustaversicherg", 1))).Count);
        }

        [Fact]
        public void Seeding_Transposition_CountsAsOne()
        {
            Assert.Single(SenderSeeding.Groups(Index(("Bank AG", 3), ("Bnak AG", 1))));
        }

        [Fact]
        public void Seeding_FilesWithoutSender_Ignored_EmptyIndex_NoGroups()
        {
            var idx = Build(("", "Foto.jpg"), ("", "Notiz.txt"));
            Assert.Empty(SenderSeeding.Groups(idx));
        }

        [Fact]
        public void Seeding_NoChaining_RepresentativeIsFixed()
        {
            // A–B und B–C je 1 Fehler, A–C 2 (unter 10 Zeichen: nicht gruppiert): C landet nicht über B bei A
            var groups = SenderSeeding.Groups(Index(("Abcdef", 5), ("Abcdeg", 2), ("Abcdgg", 1)));
            Assert.Equal(2, groups.Count);
        }
    }
}
