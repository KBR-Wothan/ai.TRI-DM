using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Absenderliste (<see cref="SenderList"/>): Langform bzw. Variante → Kurzform, Pflege, Import/Export als Text „Langform=Kurzform“; dazu
    /// die Datei naming.json mit Profil und Liste (<see cref="NamingStore"/>).
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class SenderListTests
    {
        public SenderListTests() => L.Init("de");

        static SenderList Sample()
        {
            var s = new SenderList();
            s.Add("Finanzamt Musterstadt", "FA Musterstadt");
            s.Add("Landeshauptstadt Musterstadt", "LH Musterstadt");
            s.Add("Stadt Musterstadt", "LH Musterstadt");
            s.Add("Musterversicherung a.G.", "Musterversicherung");
            s.Add("Musterbank AG", "Musterbank");
            return s;
        }

        [Fact]
        public void SenderList_ShortFor_Variants()
        {
            SenderList s = Sample();
            Assert.Equal("FA Musterstadt", s.ShortFor("Finanzamt Musterstadt"));
            Assert.Equal("FA Musterstadt", s.ShortFor("  FINANZAMT   musterstadt "));                       // Groß/Klein, Leerraum
            Assert.Equal("FA Musterstadt", s.ShortFor("Finanzamt Musterstadt."));                            // Satzzeichen
            Assert.Equal("Musterversicherung", s.ShortFor("Musterversicherung a. G."));
            Assert.Equal("LH Musterstadt", s.ShortFor("Stadt Musterstadt"));                                 // mehrere Varianten → eine Kurzform
            Assert.Equal("LH Musterstadt", s.ShortFor("Landeshauptstadt Musterstadt"));
            Assert.Equal("FA Musterstadt", s.ShortFor("fa musterstadt"));                                    // die Kurzform selbst
            Assert.Equal("Musterbank", s.ShortFor("Musterbank"));
            Assert.Null(s.ShortFor("Musterbank Filiale Nord"));
            Assert.Null(s.ShortFor(""));
            Assert.Null(s.ShortFor(" - "));
            Assert.True(SenderList.Same("Musterversicherung a.G.", "MUSTERVERSICHERUNG a. G."));
            Assert.False(SenderList.Same("Musterbank AG", "Musterbank"));
            Assert.False(SenderList.Same(" - ", "."));                                                   // ohne Buchstaben und Ziffern gleicht nichts

            // ändern (gleiche Langform: neue Kurzform), löschen
            s.Add("finanzamt musterstadt", "Finanzamt MS");
            Assert.Equal("Finanzamt MS", s.ShortFor("Finanzamt Musterstadt"));
            Assert.Equal(5, s.Entries.Count);
            Assert.Equal(("finanzamt musterstadt", "Finanzamt MS"), s.Entries[0]);
            s.Remove("Finanzamt  Musterstadt");
            Assert.Null(s.ShortFor("Finanzamt Musterstadt"));
            Assert.Equal(4, s.Entries.Count);
            s.Remove("gibt es nicht");
            Assert.Equal(4, s.Entries.Count);

            // ungültige Einträge: klare Meldung, nichts geändert
            Assert.Equal("Die Langform fehlt.", Assert.Throws<ArgumentException>(() => s.Add(" ", "X")).Message);
            Assert.Equal("Die Kurzform fehlt.", Assert.Throws<ArgumentException>(() => s.Add("X GmbH", "")).Message);
            Assert.Equal("Die Langform darf kein „=“ enthalten.", Assert.Throws<ArgumentException>(() => s.Add("A=B", "AB")).Message);
            Assert.Equal("Die Kurzform darf keinen Pfadtrenner enthalten.", Assert.Throws<ArgumentException>(() => s.Add("A GmbH", "A/B")).Message);
            Assert.Throws<ArgumentException>(() => s.Add("Zeile\nzwei", "Z"));
            Assert.Throws<ArgumentException>(() => s.Add(new string('x', SenderList.MaxLength + 1), "X"));
            Assert.Equal(4, s.Entries.Count);
        }

        [Fact]
        public void SenderList_ImportExport_RoundTrip_Problems()
        {
            SenderList s = Sample();
            string text = s.Export();
            Assert.Contains("Finanzamt Musterstadt=FA Musterstadt", text);
            SenderList back = SenderList.Import(text, out var problems);
            Assert.Empty(problems);
            Assert.Equal(s.Entries, back.Entries);

            // Kommentare und Leerzeilen zählen nicht; „=“ in der Kurzform ist erlaubt (getrennt wird am ersten); BOM und CRLF
            string file = "\uFEFF# Absender\r\n\r\nFinanzamt Musterstadt = FA Musterstadt\r\n  # eingerückt\r\nOhne Gleichheitszeichen\r\n=Kurz\r\nLang=\r\n"
                + "Notar Dr. Beispiel=Notar Beispiel\r\nfinanzamt musterstadt=FA MS\r\nA=B=C\n";
            SenderList imported = SenderList.Import(file, out problems);
            Assert.Equal(new[] { ("finanzamt musterstadt", "FA MS"), ("Notar Dr. Beispiel", "Notar Beispiel"), ("A", "B=C") }, imported.Entries);
            Assert.Equal(new[]
            {
                "Zeile 5: kein „=“ – erwartet wird „Langform=Kurzform“.",
                "Zeile 6: Die Langform fehlt.",
                "Zeile 7: Die Kurzform fehlt.",
                "Zeile 9: „finanzamt musterstadt“ stand schon in Zeile 3 – die spätere Zeile gilt.",
            }, problems);

            // leer: leere Liste, keine Probleme
            Assert.Empty(SenderList.Import("", out problems).Entries);
            Assert.Empty(problems);
        }

        [Fact]
        public void NamingStore_SavesProfileAndSenders_RepairsBadValues()
        {
            string dir = Path.Combine(Path.GetTempPath(), "aitri-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var settings = new SettingsStore(new SettingsPlace(dir, true, true, null));
                var store = new NamingStore(settings);

                // ohne Datei: Vorgaben
                var (profile, senders) = store.Load();
                Assert.Equal("{Absender} - {Betreff} - {Datum:yyMMdd}", profile.Template);
                Assert.Equal((5, 120, true, ""), (profile.MaxPages, profile.MaxNameLength, profile.ImagesIfNoText, profile.Hints));
                Assert.Empty(senders.Entries);

                profile.Template = "{Absender} {Betreff}";
                profile.Hints = "MM = Max Mustermann";
                store.Save(profile, Sample());
                string json = File.ReadAllText(Path.Combine(dir, NamingStore.FileName));
                Assert.Contains("\"Profile\"", json);
                Assert.Contains("\"Senders\"", json);
                Assert.Contains("\"Long\": \"Finanzamt Musterstadt\"", json);
                Assert.Contains("\"Short\": \"FA Musterstadt\"", json);

                var (p2, s2) = store.Load();
                Assert.Equal(("{Absender} {Betreff}", "MM = Max Mustermann"), (p2.Template, p2.Hints));
                Assert.Equal(Sample().Entries, s2.Entries);

                // von Hand verdorben: Vorgaben bzw. Grenzen, ungültige Einträge fallen weg
                File.WriteAllText(Path.Combine(dir, NamingStore.FileName),
                    """{ "Profile": { "Template": "", "Hints": null, "MaxPages": 0, "MaxNameLength": 9999 }, "Senders": [ null, { "Long": "A", "Short": "" }, { "Long": "B AG", "Short": "B" } ] }""");
                var (p3, s3) = store.Load();
                Assert.Equal(("{Absender} - {Betreff} - {Datum:yyMMdd}", "", 1, 255), (p3.Template, p3.Hints, p3.MaxPages, p3.MaxNameLength));
                Assert.Equal(new[] { ("B AG", "B") }, s3.Entries);

                // eine fehlerhafte Vorlage (unbekannter Baustein) wird ebenfalls zur Vorgabe
                File.WriteAllText(Path.Combine(dir, NamingStore.FileName), """{ "Profile": { "Template": "{Firma} - {Betreff}" } }""");
                Assert.Equal("{Absender} - {Betreff} - {Datum:yyMMdd}", store.Load().Profile.Template);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        // ---------- Begriffe (Abkürzungen) ----------

        [Fact]
        public void Terms_Abbreviate_PartOfName_RestKept_WholeWordsOnly()
        {
            var s = new SenderList();
            s.Add("Oberlandesgericht", "OLG", term: true);
            s.Add("Gesellschaft mit beschränkter Haftung", "GmbH", term: true);
            s.Add("Amtsgericht", "AG", term: true);

            Assert.Equal("OLG Brandenburg", s.Abbreviate("Oberlandesgericht Brandenburg"));
            Assert.Equal("OLG Brandenburg", s.Abbreviate("oberlandesgericht  Brandenburg".Replace("  ", " ")));
            Assert.Equal("Muster GmbH", s.Abbreviate("Muster Gesellschaft  mit beschränkter\tHaftung"));   // beliebiger Leerraum
            Assert.Equal("Oberlandesgerichtsbezirk Brandenburg", s.Abbreviate("Oberlandesgerichtsbezirk Brandenburg"));   // nur ganze Wörter
            Assert.Equal("AG Potsdam, OLG Brandenburg", s.Abbreviate("Amtsgericht Potsdam, Oberlandesgericht Brandenburg"));
            Assert.Equal("Stadtwerke", s.Abbreviate("Stadtwerke"));
            Assert.Null(s.ShortFor("Oberlandesgericht"));            // Begriffe sind keine Absender
            Assert.Empty(s.Entries);
            Assert.Equal(3, s.Terms.Count);
        }

        [Fact]
        public void Terms_Resolve_SenderVsTerm()
        {
            var s = new SenderList();
            s.Add("Oberlandesgericht", "OLG", term: true);
            s.Add("Zahnarzt Peter Müller", "Zahnarzt Müller");
            s.Add("Oberlandesgericht Celle", "OLG Celle");

            Assert.Equal(("Zahnarzt Müller", "Zahnarzt Müller", (string?)null), s.Resolve("Zahnarzt Peter Müller", null));   // Absender: ganzer Name
            Assert.Equal(((string?)null, "OLG Brandenburg", "Oberlandesgericht Brandenburg"), s.Resolve("Oberlandesgericht Brandenburg", null));
            Assert.Equal(((string?)null, "OLG Brandenburg", "Oberlandesgericht des Landes Brandenburg"),
                s.Resolve("Oberlandesgericht Brandenburg", "Oberlandesgericht des Landes Brandenburg"));
            Assert.Equal(("OLG Celle", "OLG Celle", (string?)null), s.Resolve("Oberlandesgericht Celle", null));
            Assert.Equal(((string?)null, "Neue GmbH", "Neue Gesellschaft"), s.Resolve("Neue GmbH", "Neue Gesellschaft"));
            Assert.Equal(((string?)null, (string?)null, (string?)null), s.Resolve(null, null));
        }

        [Fact]
        public void Terms_ExportImport_Merge_KindMoves()
        {
            var s = new SenderList();
            s.Add("Musterbank AG", "Musterbank");
            s.Add("Oberlandesgericht", "OLG", term: true);
            string text = s.Export();
            Assert.Contains("*Oberlandesgericht=OLG", text);
            SenderList back = SenderList.Import(text, out var problems);
            Assert.Empty(problems);
            Assert.Equal(s.All, back.All);

            back.Add("Oberlandesgericht", "OLG", term: false);         // die Art wechselt, die Stelle bleibt
            Assert.Equal(new SenderList.Item("Oberlandesgericht", "OLG", false), back.All[1]);
            Assert.Throws<ArgumentException>(() => back.Add("*Stern", "S"));

            var baseline = s.Clone();
            var mine = s.Clone();
            mine.Add("Amtsgericht", "AG", term: true);
            var theirs = s.Clone();
            theirs.Add("Notar Dr. Beispiel", "Notar Beispiel");
            SenderList merged = SenderList.Merge(baseline, mine, theirs);
            Assert.Equal(2, merged.Terms.Count);
            Assert.Equal(2, merged.Entries.Count);

            s.RenameShort("OLG", "Oberlandesger.");                     // Zusammenführen betrifft nur Absender
            Assert.Equal("OLG", s.Terms[0].Short);
        }
    }
}
