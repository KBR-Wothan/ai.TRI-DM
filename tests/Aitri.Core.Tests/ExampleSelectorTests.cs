using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using static Aitri.Core.Tests.TestArchive;

namespace Aitri.Core.Tests
{
    /// <summary>Auswahl der Beispiele für die KI (Konzept 5.7): Korrekturen, gleicher Absender, Wortähnlichkeit; nur Namen und relative Pfade.</summary>
    public class ExampleSelectorTests
    {
        static SenderList Senders()
        {
            var s = new SenderList();
            s.Add("Schornsteinfeger Muster GmbH", "Schornsteinfeger Muster");
            s.Add("Notar Dr. Beispiel", "Notar Beispiel");
            return s;
        }

        static string Name(string sender, int n, DateTime date) => $"{sender} - Rechnung {n} - {date:yyMMdd}.pdf";

        static LearnedEntry Learned(string sha, string sender, bool corrected, string name, string folder, DateTime? time = null, string? root = null)
            => new(sha, root ?? Root, "KI - Vorschlag - 240101.pdf", "KI", name, folder, sender, corrected, time ?? new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc));

        const string Text = "Rechnung der Schornsteinfeger Muster GmbH für das Gartenhaus";

        [Fact]
        public void Select_CorrectionsThenSameSender_Max30()
        {
            var files = new List<(string, string, DateTime?)>();
            for (int i = 0; i < 40; i++) files.Add((@"Haus\Schornsteinfeger", Name("Schornsteinfeger Muster", i, new DateTime(2024, 1, 1).AddDays(i)), null));
            for (int i = 0; i < 20; i++) files.Add(("Recht", Name("Notar Beispiel", i, new DateTime(2023, 1, 1).AddDays(i)), null));
            ArchiveIndex idx = Build(files);
            var learned = new List<LearnedEntry>
            {
                Learned("c1", "Schornsteinfeger Muster", true, "Schornsteinfeger Muster - Korrektur 1 - 250101.pdf", @"Haus\Schornsteinfeger", new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)),
                Learned("c2", "Schornsteinfeger Muster", true, "Schornsteinfeger Muster - Korrektur 2 - 250102.pdf", @"Haus\Schornsteinfeger", new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc)),
                Learned("c3", "Schornsteinfeger Muster", true, "Schornsteinfeger Muster - Korrektur 3 - 250103.pdf", @"Haus\Schornsteinfeger", new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc)),
                Learned("n1", "Notar Beispiel", true, "Notar Beispiel - Korrektur - 250104.pdf", "Recht"),
                Learned("n2", "Notar Beispiel", true, "Notar Beispiel - Korrektur B - 250105.pdf", "Recht"),
                Learned("x1", "Schornsteinfeger Muster", true, "Schornsteinfeger Muster - Fremd - 250106.pdf", @"Anderswo", root: @"Y:\AndereWurzel"),
            };

            var picked = ExampleSelector.Select(idx, learned, Senders(), Text, 30);

            Assert.Equal(30, picked.Count);
            // zuerst die Korrekturen zum Absender, neue zuerst
            Assert.Equal(new[] { "Schornsteinfeger Muster - Korrektur 3 - 250103", "Schornsteinfeger Muster - Korrektur 2 - 250102", "Schornsteinfeger Muster - Korrektur 1 - 250101" },
                picked.Take(3).Select(e => e.Name));
            Assert.All(picked.Take(3), e => Assert.True(e.FromCorrection));
            // dann das Archiv mit demselben Absender
            Assert.All(picked.Skip(3), e => Assert.False(e.FromCorrection));
            Assert.All(picked.Skip(3), e => Assert.StartsWith("Schornsteinfeger Muster - Rechnung", e.Name));
            Assert.All(picked, e => Assert.NotEqual("Anderswo", e.Folder));

            // genug Platz: danach der Rest (Korrekturen eines anderen Absenders, Notar), nie die fremde Wurzel
            var all = ExampleSelector.Select(idx, learned, Senders(), Text, 200);
            Assert.Equal(3 + 40 + 20 + 2, all.Count);
            Assert.True(Array.FindIndex(all.ToArray(), e => e.Name.StartsWith("Notar")) >= 43);
            Assert.DoesNotContain(all, e => e.Folder == "Anderswo");
            Assert.Equal(all.Count, all.Select(e => (e.Folder, e.Name)).Distinct().Count());
        }

        [Fact]
        public void Select_ApprovedWithoutCorrection_SameStageAsArchive_ArchiveDuplicateDropped()
        {
            ArchiveIndex idx = Build(
                (@"Haus\Schornsteinfeger", "Schornsteinfeger Muster - Rechnung A - 230101.pdf"),
                (@"Haus\Schornsteinfeger", "Schornsteinfeger Muster - Rechnung B - 220101.pdf"));
            // die freigegebene Datei liegt inzwischen auch im Archiv: nur einmal, und zwar die Freigabe
            var learned = new[]
            {
                Learned("f1", "Schornsteinfeger Muster", false, "Schornsteinfeger Muster - Rechnung A - 230101.pdf", @"Haus\Schornsteinfeger", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)),
            };
            var picked = ExampleSelector.Select(idx, learned, Senders(), Text, 30);
            Assert.Equal(new[] { "Schornsteinfeger Muster - Rechnung A - 230101", "Schornsteinfeger Muster - Rechnung B - 220101" }, picked.Select(e => e.Name));
        }

        [Fact]
        public void Select_NewerFirst()
        {
            ArchiveIndex idx = Build(
                ("A", "Schornsteinfeger Muster - Rechnung 2022 - 220301.pdf"),
                ("A", "Schornsteinfeger Muster - Rechnung 2024 - 240301.pdf"),
                ("A", "Schornsteinfeger Muster - Rechnung 2023 - 230301.pdf"));
            var picked = ExampleSelector.Select(idx, [], Senders(), Text, 30);
            Assert.Equal(new[] { "Schornsteinfeger Muster - Rechnung 2024 - 240301", "Schornsteinfeger Muster - Rechnung 2023 - 230301", "Schornsteinfeger Muster - Rechnung 2022 - 220301" },
                picked.Select(e => e.Name));
        }

        [Fact]
        public void Select_NewerFirst_ByModifiedWhenNoDate()
        {
            ArchiveIndex idx = Build([
                ("A", "Schornsteinfeger Muster - Alt.pdf", new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
                ("A", "Schornsteinfeger Muster - Neu.pdf", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc))]);
            Assert.Equal(new[] { "Schornsteinfeger Muster - Neu", "Schornsteinfeger Muster - Alt" }, ExampleSelector.Select(idx, [], Senders(), Text, 30).Select(e => e.Name));
        }

        [Fact]
        public void Select_RestBySimilarity_WordsFromThreeLetters_NoDigits()
        {
            ArchiveIndex idx = Build(
                (@"Haus\Garten", "Firma Eins - Gartenhaus Dach Reparatur - 240101.pdf"),
                (@"Auto", "Firma Zwei - Reifen Wechsel - 240101.pdf"),
                (@"Haus", "Firma Drei - Dach 123 Gartenhaus - 230101.pdf"));
            // kein Absender passt (Text nennt keinen aus der Liste): Rangfolge nur nach Wortähnlichkeit
            var picked = ExampleSelector.Select(idx, [], new SenderList(), "Reparatur des Daches am Gartenhaus Dach Reparatur", 30);
            Assert.Equal("Firma Eins - Gartenhaus Dach Reparatur - 240101", picked[0].Name);
            Assert.Equal("Firma Zwei - Reifen Wechsel - 240101", picked[^1].Name);
            Assert.Equal(3, picked.Count);
        }

        [Fact]
        public void Select_SenderFoundByShortOrLongForm_IgnoringCase_WholeWordsOnly()
        {
            ArchiveIndex idx = Build(("A", "Notar Beispiel - Vertrag - 240101.pdf"), ("B", "Schornsteinfeger Muster - Rechnung - 240101.pdf"));
            // nur die Langform „Notar Dr. Beispiel“ steht im Text, in anderer Schreibweise und mit Zeilenumbruch
            var picked = ExampleSelector.Select(idx, [], Senders(), "an NOTAR Dr.\nBeispiel, Musterstadt", 1);
            Assert.Equal("Notar Beispiel - Vertrag - 240101", picked[0].Name);
            // Teil eines längeren Worts zählt nicht
            var none = new SenderList();
            none.Add("Bank", "Bank");
            ArchiveIndex bank = Build(("A", "Bank - Auszug - 240101.pdf"), ("B", "Zeta - Brief - 250101.pdf"));
            Assert.Equal("Zeta - Brief - 250101", ExampleSelector.Select(bank, [], none, "Das Bankgeheimnis gilt", 2)[0].Name);
        }

        [Fact]
        public void Select_NoAbsolutePaths()
        {
            ArchiveIndex idx = Build(("Haus", "Notar Beispiel - Vertrag - 240101.pdf"), (@"Haus\Unten", "Notar Beispiel - Zweiter - 240102.pdf"));
            var odd = new[]
            {
                Learned("o1", "Notar Beispiel", true, "Notar Beispiel - Laufwerk - 250101.pdf", @"C:\Users\jemand\Archiv\Haus"),
                Learned("o2", "Notar Beispiel", true, "Notar Beispiel - Netz - 250101.pdf", @"\\server\freigabe\Haus"),
                Learned("o3", "Notar Beispiel", true, "Notar Beispiel - Wurzel - 250101.pdf", @"\Haus"),
                Learned("o4", "Notar Beispiel", true, "Notar Beispiel - Hoch - 250101.pdf", @"..\Fremd"),
                Learned("o5", "Notar Beispiel", true, @"C:\Users\jemand\Notar Beispiel - Pfadname - 250101.pdf", "Haus"),
                Learned("o6", "Notar Beispiel", true, "Notar Beispiel - Laufwerk2 - 250101.pdf", "D:Haus"),
                Learned("o7", "Notar Beispiel", true, "Notar Beispiel - Gut - 250101.pdf", Path.Combine(Root, "Haus")),   // die Wurzel selbst steht nie in einem Ergebnis
                Learned("ok", "Notar Beispiel", true, "Notar Beispiel - Ordentlich - 250101.pdf", @"Haus\Unten"),
            };

            var picked = ExampleSelector.Select(idx, odd, Senders(), "Notar Beispiel", 50);
            var folders = ExampleSelector.FolderList(idx, picked);

            Assert.Contains(picked, e => e.Name.EndsWith("Ordentlich - 250101"));
            Assert.Equal(1, picked.Count(e => e.FromCorrection));   // nur die ordentliche Korrektur
            foreach (string text in picked.SelectMany(e => new[] { e.Name, e.Folder }).Concat(folders))
            {
                Assert.False(Path.IsPathRooted(text), text);
                Assert.False(text.Length >= 2 && text[1] == ':', text);
                Assert.DoesNotContain(@"\\", text);
                Assert.DoesNotContain(Root, text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("..", text);
            }
            Assert.DoesNotContain(picked, e => e.Name.Contains('\\') || e.Name.Contains('/'));
        }

        [Fact]
        public void Select_Max_Zero_Empty_EmptyIndex_Empty()
        {
            ArchiveIndex idx = Build(("A", "Notar Beispiel - Vertrag - 240101.pdf"));
            Assert.Empty(ExampleSelector.Select(idx, [], Senders(), "Notar Beispiel", 0));
            Assert.Empty(ExampleSelector.Select(Build(Array.Empty<(string, string)>()), [], Senders(), "Notar Beispiel", 30));
            Assert.Single(ExampleSelector.Select(idx, [], Senders(), "Notar Beispiel", 5));
        }

        [Fact]
        public void FolderList_SmallTree_All()
        {
            ArchiveIndex idx = Build(("A\\B", "X - y - 240101.pdf"));
            Assert.Equal(new[] { "A", @"A\B" }, ExampleSelector.FolderList(idx, []).OrderBy(x => x, StringComparer.Ordinal));
        }

        [Fact]
        public void FolderList_LargeTree_Trimmed()
        {
            var folders = new List<string>();
            for (int t = 0; t < 10; t++)
            {
                folders.Add("T" + t.ToString("D2"));
                for (int u = 0; u < 49; u++) folders.Add($"T{t:D2}\\U{u:D2}");
            }
            ArchiveIndex idx = Build([], folders);
            Assert.Equal(500, idx.Folders.Count);

            var picked = new[] { new Example("a", @"T03\U05", false), new Example("b", @"T07\U01\Tief", true), new Example("c", "", false) };
            var list = ExampleSelector.FolderList(idx, picked);

            Assert.Equal(10 + 2 * 49, list.Count);   // oberste Ebene plus die Unterordner von T03 und T07
            Assert.Equal(10, list.Count(f => !f.Contains('\\')));
            Assert.Equal(49, list.Count(f => f.StartsWith(@"T03\")));
            Assert.Equal(49, list.Count(f => f.StartsWith(@"T07\")));
            Assert.DoesNotContain(list, f => f.StartsWith(@"T05\"));

            // mit großem Höchstwert alle
            Assert.Equal(500, ExampleSelector.FolderList(idx, picked, 500).Count);
        }

        [Fact]
        public void Learned_OtherRoot_Ignored_NotDeleted()
        {
            using var t = new TempTree("aitri-learned-sel-");
            var store = new LearnedStore(t.P("Jobs/Belege"));
            store.Add(Learned("a1", "Notar Beispiel", true, "Notar Beispiel - Eigene - 250101.pdf", "Recht"));
            store.Add(Learned("b1", "Notar Beispiel", true, "Notar Beispiel - Andere Wurzel - 250101.pdf", "Recht", root: @"Y:\Anderes Archiv"));
            ArchiveIndex idx = Build(("Recht", "Notar Beispiel - Vertrag - 240101.pdf"));

            var picked = ExampleSelector.Select(idx, store.All(), Senders(), "Notar Beispiel", 30);

            Assert.DoesNotContain(picked, e => e.Name.Contains("Andere Wurzel"));
            Assert.Contains(picked, e => e.Name.Contains("Eigene"));
            Assert.Equal(2, store.All().Count);   // nichts gelöscht
            // Wurzeln gleich bis auf Schreibweise und Schlusstrenner
            store.Add(Learned("c1", "Notar Beispiel", true, "Notar Beispiel - Gleiche Wurzel - 250101.pdf", "Recht", root: Root.ToLowerInvariant() + @"\"));
            Assert.Contains(ExampleSelector.Select(idx, store.All(), Senders(), "Notar Beispiel", 30), e => e.Name.Contains("Gleiche Wurzel"));
        }
    }
}
