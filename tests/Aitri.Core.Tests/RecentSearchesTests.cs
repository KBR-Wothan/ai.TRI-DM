using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>„Zuletzt benutzte Suchen“ (Konzept 5.3): höchstens 20, die neueste zuerst, jede einmal; searches.json hin und zurück; löschbar.</summary>
    public class RecentSearchesTests
    {
        static SearchQuery Q(string text, SearchWhere where = SearchWhere.CurrentFolder, string folder = @"C:\Archiv")
            => new(text, "", NameMode.Pattern, null, 0, where, [folder], UseIndex: true);

        [Fact]
        public void RecentSearches_MaxAndOrder_RoundTrip_Clear()
        {
            var recent = new RecentSearches();
            int changed = 0;
            recent.Changed += () => changed++;
            for (int i = 0; i < 25; i++) recent.Add(Q("Begriff " + i));
            Assert.Equal(RecentSearches.Max, recent.All.Count);
            Assert.Equal(20, RecentSearches.Max);
            Assert.Equal("Begriff 24", recent.All[0].Text);   // die neueste zuerst
            Assert.Equal("Begriff 5", recent.All[^1].Text);   // die ältesten fallen weg
            Assert.Equal(25, changed);

            // dieselbe Suche noch einmal: nach vorn, nicht doppelt (auch mit neuen Listen gleichen Inhalts)
            recent.Add(Q("Begriff 10"));
            Assert.Equal("Begriff 10", recent.All[0].Text);
            Assert.Single(recent.All, q => q.Text == "Begriff 10");
            Assert.Equal(RecentSearches.Max, recent.All.Count);
            // anderer Ort: eine eigene Suche
            recent.Add(Q("Begriff 10", SearchWhere.AllLocations));
            Assert.Equal(2, recent.All.Count(q => q.Text == "Begriff 10"));

            // alle Felder kommen über searches.json zurück
            var full = new SearchQuery("\"Rechnung R-1043\" -Entwurf", "*.pdf;*.docx", NameMode.Contains,
                new FilterCriteria([@"pdf", @"docx"], 1024, 5L << 20, new DateTime(2026, 1, 2), new DateTime(2026, 12, 31), null, null),
                FileAttributes.ReadOnly | FileAttributes.Archive, SearchWhere.MarkedFolders, [@"C:\Archiv\A", @"C:\Archiv\B"], UseIndex: false);
            recent.Add(full);
            string dir = Path.Combine(Path.GetTempPath(), "aitri-recent-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new SettingsStore(new SettingsPlace(dir, false, true, null));
                store.Save(SettingsStore.SearchesFile, recent.ToFile());
                Assert.True(File.Exists(Path.Combine(dir, @"searches.json")));
                var loaded = new RecentSearches();
                loaded.Load(store.Load<RecentSearchesFile>(SettingsStore.SearchesFile).Items);
                Assert.Equal(recent.All.Select(RecentSearches.Key), loaded.All.Select(RecentSearches.Key));
                SearchQuery back = loaded.All[0];
                Assert.Equal(full.Text, back.Text);
                Assert.Equal(full.Name, back.Name);
                Assert.Equal(NameMode.Contains, back.NameMode);
                Assert.Equal(new[] { "pdf", "docx" }, back.Criteria!.Extensions);
                Assert.Equal(1024, back.Criteria.MinBytes);
                Assert.Equal(5L << 20, back.Criteria.MaxBytes);
                Assert.Equal(new DateTime(2026, 1, 2), back.Criteria.ModifiedFrom);
                Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Archive, back.AttributesSet);
                Assert.Equal(SearchWhere.MarkedFolders, back.Where);
                Assert.Equal(new[] { @"C:\Archiv\A", @"C:\Archiv\B" }, back.Folders);
                Assert.False(back.UseIndex);

                // beim Start im Hintergrund geladen, während schon gesucht wurde: das Neue bleibt vorn, Doppelte zählen einmal
                var early = new RecentSearches();
                early.Add(Q("ganz neu"));
                early.Add(full);
                early.Load(loaded.All);
                Assert.Equal(full.Text, early.All[0].Text);
                Assert.Equal("ganz neu", early.All[1].Text);
                Assert.Equal(RecentSearches.Max, early.All.Count);
                Assert.Single(early.All, q => RecentSearches.Key(q) == RecentSearches.Key(full));
                Assert.True(early.Loaded);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }

            // M2: vor dem Laden gesucht, die Datei leer bzw. fehlt: nach dem Laden kommt trotzdem Changed (sonst bliebe die Suche ungespeichert)
            var unsaved = new RecentSearches();
            unsaved.Add(Q("vor dem Laden"));
            int afterLoad = 0;
            unsaved.Changed += () => afterLoad++;
            unsaved.Load([]);
            Assert.Equal(1, afterLoad);
            Assert.True(unsaved.Loaded);

            changed = 0;
            recent.Clear();
            Assert.Empty(recent.All);
            Assert.Equal(1, changed);
        }
    }
}
