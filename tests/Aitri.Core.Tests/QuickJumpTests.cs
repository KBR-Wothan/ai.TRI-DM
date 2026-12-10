using System;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    public class QuickJumpTests
    {
        static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

        static VisitStore Store(params (string Path, int Count, int DaysAgo)[] items)
        {
            var s = new VisitStore();
            foreach (var (p, c, d) in items) s.Items.Add(new Visit(p, c, Now.AddDays(-d)));
            return s;
        }

        [Fact]
        public void Rank_AllTokensMustMatch()
        {
            var v = Store((@"C:\Kunden\Meier\Angebote", 3, 0), (@"C:\Kunden\Schulz\Angebote", 3, 0), (@"C:\Privat\Meier", 3, 0));
            var hits = QuickJump.Rank("meier angebote", v, new Favorites(), Now);
            Assert.Equal(new[] { @"C:\Kunden\Meier\Angebote" }, hits.Select(h => h.Path));
            Assert.Empty(QuickJump.Rank("meier   xyz", v, new Favorites(), Now));
        }

        [Fact]
        public void Rank_RecentBeatsOldWithSameCount()
        {
            var v = Store((@"C:\alt\x", 5, 28), (@"C:\neu\x", 5, 0));
            var hits = QuickJump.Rank("x", v, new Favorites(), Now);
            Assert.Equal(@"C:\neu\x", hits[0].Path);
            Assert.Equal(5 * 0.25, hits[1].Score * 1.0 / 3, 6); // 28 Tage = zwei Halbwertszeiten, Endung "x" wirkt ×3
        }

        [Fact]
        public void Rank_LastSegmentBoost()
        {
            var v = Store((@"C:\Kunde A\Angebote", 4, 0), (@"C:\Angebote-Archiv\2019", 4, 0));
            var hits = QuickJump.Rank("ang", v, new Favorites(), Now);
            Assert.Equal(@"C:\Kunde A\Angebote", hits[0].Path);
            Assert.Equal(12, hits[0].Score, 6);
            Assert.Equal(4, hits[1].Score, 6);
        }

        [Fact]
        public void Rank_FavoriteFirst()
        {
            var v = Store((@"C:\a\oft", 500, 0));
            var f = new Favorites();
            f.Items.Add(new Favorite("Wichtig", @"C:\a\selten", 1));
            var hits = QuickJump.Rank("a", v, f, Now);
            Assert.Equal(@"C:\a\selten", hits[0].Path);
            Assert.True(hits[0].IsFavorite);
            Assert.False(hits[1].IsFavorite);
        }

        [Fact]
        public void Rank_EmptyQuery_FavoritesThenFrequent()
        {
            var v = Store((@"C:\x\selten", 1, 0), (@"C:\x\oft", 9, 0), (@"C:\x\mittel", 4, 0));
            var f = new Favorites();
            f.Items.Add(new Favorite("F", @"C:\x\fav", null));
            foreach (string q in new[] { "", "   " })
                Assert.Equal(new[] { @"C:\x\fav", @"C:\x\oft", @"C:\x\mittel", @"C:\x\selten" }, QuickJump.Rank(q, v, f, Now).Select(h => h.Path));
        }

        [Fact]
        public void Rank_FavoriteAndVisitForSamePath_OneHit()
        {
            var v = Store((@"C:\Daten\", 2, 0));
            var f = new Favorites();
            f.Items.Add(new Favorite("D", @"c:\daten", 2));
            var hits = QuickJump.Rank("", v, f, Now);
            Assert.Single(hits);
            Assert.True(hits[0].IsFavorite);
        }

        [Fact]
        public void Rank_TieShorterPathFirst_AndMaxAndLongQuery()
        {
            var v = Store((@"C:\proj\abc", 1, 0), (@"C:\proj\ab", 1, 0), (@"C:\proj\a", 1, 0));
            Assert.Equal(new[] { @"C:\proj\a", @"C:\proj\ab" }, QuickJump.Rank("proj", v, new Favorites(), Now, max: 2).Select(h => h.Path));
            Assert.Empty(QuickJump.Rank(@"C:\proj\abc\und\viel\laenger", v, new Favorites(), Now));
        }

        [Fact]
        public void Store_RecordCountsAndNormalizesPath()
        {
            var s = new VisitStore();
            s.Record(@"C:\a\", Now);
            s.Record(@"c:\A", Now.AddHours(1));
            Assert.Single(s.All);
            Assert.Equal(2, s.All[0].Count);
            Assert.Equal(Now.AddHours(1), s.All[0].LastUtc);
            s.Remove(@"C:\a");
            Assert.Empty(s.All);
            s.Record(@"C:\b", Now);
            s.Clear();
            Assert.Empty(s.All);
        }

        [Fact]
        public void Store_Cap2000_DropsLowest()
        {
            var s = new VisitStore();
            for (int i = 0; i < 2000; i++) s.Record($@"C:\d\{i}", Now);
            s.Record(@"C:\d\0", Now);                   // Eintrag 0 hat jetzt 2 Besuche
            s.Record(@"C:\d\neu", Now.AddDays(1));      // Nummer 2001: ein Eintrag mit 1 Besuch fällt weg
            Assert.Equal(2000, s.All.Count);
            Assert.Contains(s.All, x => x.Path == @"C:\d\0");
            Assert.Contains(s.All, x => x.Path == @"C:\d\neu");
            Assert.DoesNotContain(s.All, x => x.Path == @"C:\d\1");   // ältester unter den gleich Schwachen
        }


        [Fact]
        public void Rank_CaseSensitiveComparer_KeepsCaseVariantsApart()
        {
            var v = new VisitStore(StringComparer.Ordinal);
            v.Record(@"C:\a\Foo", Now);
            v.Record(@"C:\a\foo", Now);
            Assert.Equal(2, v.All.Count);
            var f = new Favorites(StringComparer.Ordinal);
            f.Items.Add(new Favorite("F", @"C:\a\foo", null));
            var hits = QuickJump.Rank("foo", v, f, Now);
            Assert.Equal(2, hits.Count);
            Assert.True(hits.Single(h => h.Path == @"C:\a\foo").IsFavorite);
            Assert.False(hits.Single(h => h.Path == @"C:\a\Foo").IsFavorite);
            Assert.NotNull(f.ByPath(@"C:\a\foo"));
            Assert.Null(f.ByPath(@"C:\a\FOO"));
            Assert.NotNull(new Favorites { Items = { new Favorite("F", @"C:\a\foo", null) } }.ByPath(@"c:\A\FOO"));
        }        [Fact]
        public void Favorites_ByKey()
        {
            var f = new Favorites();
            f.Items.Add(new Favorite("A", @"C:\a", 1));
            f.Items.Add(new Favorite("B", @"C:\b", null));
            f.Items.Add(new Favorite("C", @"C:\c", 3));
            Assert.Equal("C", f.ByKey(3)?.Name);
            Assert.Null(f.ByKey(2));
        }
    }
}
