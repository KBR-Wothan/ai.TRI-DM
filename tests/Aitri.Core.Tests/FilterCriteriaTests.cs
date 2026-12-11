using System;
using System.Globalization;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Kriterienfilter der Ordneransicht (<see cref="FilterCriteria"/>, <see cref="DirectoryView.SetCriteria"/>): Endung, Größe, Datum, Name,
    /// nur Ordner/Dateien; UND mit dem Textfilter; Markieren nach Kriterien; Esc leert beides; Anzeige in der Statuszeile.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class FilterCriteriaTests
    {
        public FilterCriteriaTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        const long KB = 1024, MB = 1024 * 1024;
        static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;
        static readonly DateTime Day = new(2026, 12, 2);   // lokales Datum

        static FileEntry F(string name, long size, DateTime local)
            => new() { Name = name, Kind = EntryKind.File, Size = size, ModifiedUtc = DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime() };

        static FileEntry D(string name, DateTime local)
            => new() { Name = name, Kind = EntryKind.Directory, ModifiedUtc = DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime() };

        static DirectoryView Make(params FileEntry[] entries)
        {
            var v = new DirectoryView(Cmp);
            v.SetEntries(entries, hasParent: true);
            return v;
        }

        static string[] Names(DirectoryView v) => v.Visible.Select(i => i.Entry.Name).ToArray();

        static string[] Marked(DirectoryView v) => v.Visible.Where(i => i.Marked).Select(i => i.Entry.Name).ToArray();

        static FilterCriteria C(string[]? ext = null, long? min = null, long? max = null, DateTime? from = null, DateTime? to = null,
            string? name = null, bool? folders = null) => new(ext, min, max, from, to, name, folders);

        static DirectoryView Sample() => Make(
            F("Rechnung.PDF", 6 * MB, Day.AddHours(10)),
            F("klein.pdf", 100, Day),
            F("grenze.pdf", 5 * MB, Day),                         // genau die Mindestgröße: gehört dazu
            F("alt.pdf", 6 * MB, Day.AddMinutes(-1)),             // eine Minute vor dem Von-Tag
            F("bild.jpg", 6 * MB, Day.AddDays(1).AddHours(23)),   // am Ende des Bis-Tags
            F("neu.jpg", 6 * MB, Day.AddDays(2)),                 // Mitternacht danach: nicht mehr
            F("archiv.tar.gz", 6 * MB, Day),
            F(".pdf", 6 * MB, Day),                               // Name ohne Endung (wie .gitignore)
            D("Ordner", Day.AddYears(-5)),
            D("Rechnungen 2026", Day));

        [Fact]
        public void Criteria_Size_Date_Ext_Name()
        {
            var v = Sample();
            Assert.Null(v.Criteria);

            // Endung ohne Punkt und ohne Groß/Klein, Mindestgröße einschließlich, ab dem ganzen Von-Tag; Ordner bleiben sichtbar, ".." immer
            v.SetCriteria(C(ext: ["pdf"], min: 5 * MB, from: Day));
            Assert.Equal(new[] { "..", "Ordner", "Rechnungen 2026", "grenze.pdf", "Rechnung.PDF" }, Names(v));
            Assert.NotNull(v.Criteria);

            // Höchstgröße einschließlich; bis einschließlich des ganzen Tages
            v.SetCriteria(C(max: 6 * MB, from: Day, to: Day.AddDays(1), folders: false));
            Assert.Equal(new[] { "..", ".pdf", "archiv.tar.gz", "bild.jpg", "grenze.pdf", "klein.pdf", "Rechnung.PDF" }, Names(v));
            v.SetCriteria(C(max: 5 * MB, folders: false));
            Assert.Equal(new[] { "..", "grenze.pdf", "klein.pdf" }, Names(v));

            // mehrteilige und mehrere Endungen; ".pdf" allein hat keine Endung
            v.SetCriteria(C(ext: ["tar.gz", "JPG"]));
            Assert.Equal(new[] { "..", "Ordner", "Rechnungen 2026", "archiv.tar.gz", "bild.jpg", "neu.jpg" }, Names(v));

            // Name enthält, ohne Groß/Klein – gilt mit „nur Ordner“ auch für Ordner, Datum ebenso
            v.SetCriteria(C(name: "RECHNUNG"));
            Assert.Equal(new[] { "..", "Ordner", "Rechnungen 2026", "Rechnung.PDF" }, Names(v));
            v.SetCriteria(C(name: "rechnung", folders: true));
            Assert.Equal(new[] { "..", "Rechnungen 2026" }, Names(v));
            v.SetCriteria(C(from: Day, folders: true));
            Assert.Equal(new[] { "..", "Rechnungen 2026" }, Names(v));
            v.SetCriteria(C(folders: true));
            Assert.Equal(new[] { "..", "Ordner", "Rechnungen 2026" }, Names(v));

            // nur Dateien: alle Dateien, kein Ordner
            v.SetCriteria(C(folders: false));
            Assert.Equal(1 + 8, v.Visible.Count);   // ".." und die 8 Dateien

            // aufgehoben: wieder alles
            v.SetCriteria(null);
            Assert.Null(v.Criteria);
            Assert.Equal(11, v.Visible.Count);
        }

        [Fact]
        public void Criteria_Mark_SelectsOnlyMatchingVisibleEntries()
        {
            var v = Sample();
            // Ordner werden ohne „nur Ordner“ nicht markiert (wie beim Muster)
            v.MarkCriteria(C(ext: ["pdf"], min: 5 * MB), mark: true);
            Assert.Equal(new[] { "alt.pdf", "grenze.pdf", "Rechnung.PDF" }.Order(), Marked(v).Order());
            v.MarkCriteria(C(name: "alt"), mark: false);
            Assert.Equal(new[] { "grenze.pdf", "Rechnung.PDF" }.Order(), Marked(v).Order());
            v.MarkCriteria(C(folders: true, name: "ordner"), mark: true);
            Assert.Contains("Ordner", Marked(v));
            Assert.DoesNotContain(v.Visible, i => i.IsParent && i.Marked);

            // nur sichtbare Einträge (Textfilter)
            v.UnmarkAll();
            v.SetFilter("bild");
            v.MarkCriteria(C(ext: ["jpg"]), mark: true);
            v.SetFilter("");
            Assert.Equal(new[] { "bild.jpg" }, Marked(v));
        }

        [Fact]
        public void Criteria_AndTextFilter_Combine()
        {
            var v = Sample();
            v.SetFilter("re");
            v.SetCriteria(C(ext: ["pdf"]));
            // UND: Textfilter gilt für alle Einträge (auch Ordner), die Kriterien nur für Dateien
            Assert.Equal(new[] { "..", "Rechnungen 2026", "grenze.pdf", "Rechnung.PDF" }, Names(v));
            Assert.Equal("re", v.Filter);

            // Textfilter leeren lässt die Kriterien stehen und umgekehrt
            v.SetFilter("");
            Assert.NotNull(v.Criteria);
            Assert.Equal(new[] { "..", "Ordner", "Rechnungen 2026", "alt.pdf", "grenze.pdf", "klein.pdf", "Rechnung.PDF" }, Names(v));
            v.SetFilter("re");
            v.SetCriteria(null);
            Assert.Equal("re", v.Filter);
            Assert.Equal(new[] { "..", "Rechnungen 2026", "grenze.pdf", "Rechnung.PDF" }, Names(v));

            // Markierungen überleben das Filtern; die Zusammenfassung zählt alle
            v.SetCriteria(C(ext: ["jpg"]));
            Assert.Equal(new[] { "..", "Rechnungen 2026" }, Names(v));   // keine passende Datei; der Ordner bleibt
            Assert.Equal(10, v.Summary().Total);
        }

        [Fact]
        public void Criteria_EscClearsTextAndCriteria_BackspaceOnlyText()
        {
            var v = Sample();
            Assert.Equal(TypeAheadResult.None, TypeAhead.Handle(v, new KeyChord(Mods.None, "Escape"), null));

            // nur Kriterien: Esc leert sie
            v.SetCriteria(C(ext: ["pdf"]));
            Assert.Equal(TypeAheadResult.FilterChanged, TypeAhead.Handle(v, new KeyChord(Mods.None, "Escape"), null));
            Assert.Null(v.Criteria);
            Assert.Equal(11, v.Visible.Count);

            // beides: Rücktaste nimmt nur Text weg, Esc leert beides
            v.SetCriteria(C(ext: ["pdf"]));
            TypeAhead.Handle(v, new KeyChord(Mods.None, ""), "kl");
            TypeAhead.Handle(v, new KeyChord(Mods.None, "Back"), null);
            Assert.Equal("k", v.Filter);
            Assert.NotNull(v.Criteria);
            Assert.Equal(TypeAheadResult.FilterChanged, TypeAhead.Handle(v, new KeyChord(Mods.None, "Escape"), null));
            Assert.Equal("", v.Filter);
            Assert.Null(v.Criteria);

            // Rücktaste ohne Text geht weiterhin nach oben, auch mit Kriterien
            v.SetCriteria(C(ext: ["pdf"]));
            Assert.Equal(TypeAheadResult.GoParent, TypeAhead.Handle(v, new KeyChord(Mods.None, "Back"), null));
            Assert.NotNull(v.Criteria);
        }

        [Fact]
        public void Criteria_Describe_ForStatusLine()
        {
            L.Init("de");
            var de = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("*.pdf, ≥ 5 MB, ab 02.12.2026", C(ext: ["pdf"], min: 5 * MB, from: Day).Describe(de));
            Assert.Equal("*.jpg;*.tar.gz, ≤ 1,5 KB, bis 03.12.2026", C(ext: ["jpg", "tar.gz"], max: 1536, to: Day.AddDays(1)).Describe(de));
            Assert.Equal("nur Ordner, Name enthält „rech“", C(name: "rech", folders: true).Describe(de));
            Assert.Equal("nur Dateien, ≥ 0 B", C(min: 0, folders: false).Describe(de));
            Assert.Equal("*.pdf, ≥ 2 GB, ab 2026-12-02", C(ext: ["pdf"], min: 2 * 1024 * MB, from: Day).Describe(CultureInfo.InvariantCulture));
            Assert.Equal("≥ 1 KB, ≤ 10 KB", C(min: KB, max: 10 * KB).Describe(de));
        }
    }
}
