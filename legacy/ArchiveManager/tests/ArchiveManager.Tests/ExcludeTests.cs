using System.Collections.Generic;
using Xunit;

namespace ToxArchiv.Tests
{
    public class ExcludeTests
    {
        static ExcludeRules R(bool junk, string quarantine, params string[] p)
        {
            return new ExcludeRules(p, junk, quarantine);
        }

        [Fact]
        public void Name_Pattern_AnyLevel()
        {
            var r = R(false, null, "*.tmp");
            Assert.True(r.Matches("a/b/x.TMP", false, @"C:\q\a\b\x.TMP"));
            Assert.True(r.Matches("x.tmp", false, @"C:\q\x.tmp"));
            Assert.False(r.Matches("a/x.txt", false, @"C:\q\a\x.txt"));
        }

        [Fact]
        public void Folder_Pattern()
        {
            var r = R(false, null, "Temp/");
            Assert.True(r.Matches("x/Temp", true, @"C:\q\x\Temp"));
            Assert.False(r.Matches("Temp", false, @"C:\q\Temp"));
            Assert.True(r.Matches("x/Temp/y.txt", false, @"C:\q\x\Temp\y.txt"));
        }

        [Fact]
        public void Rooted_Pattern()
        {
            var r = R(false, null, "a/b/");
            Assert.True(r.Matches("a/b", true, @"C:\q\a\b"));
            Assert.False(r.Matches("x/a/b", true, @"C:\q\x\a\b"));
            Assert.True(r.Matches("a/b/c.txt", false, @"C:\q\a\b\c.txt"));
            Assert.False(r.Matches("a/b", false, @"C:\q\a\b"));
        }

        [Fact]
        public void Junk_Uses_Rules()
        {
            Assert.True(R(true, null).Matches("x/Thumbs.db", false, @"C:\q\x\Thumbs.db"));
            Assert.False(R(false, null).Matches("x/Thumbs.db", false, @"C:\q\x\Thumbs.db"));
        }

        [Fact]
        public void Quarantine_AlwaysExcluded()
        {
            var r = R(false, null);
            var q = new ExcludeRules(new string[0], false, @"C:\Daten\Quarantaene\");
            Assert.True(q.Matches("Quarantaene", true, @"c:\daten\quarantaene"));
            Assert.True(q.Matches("Quarantaene/x.txt", false, @"C:\Daten\Quarantaene\x.txt"));
            Assert.False(q.Matches("Quarantaene2/x.txt", false, @"C:\Daten\Quarantaene2\x.txt"));
            Assert.False(new ExcludeRules(new string[0], false, "").Matches("a", false, @"C:\Daten\a"));
        }

        [Fact]
        public void Escape_SpecialChars()
        {
            Assert.Equal(@"a\[1\]/\{x\}\*\?.pdf", ExcludeRules.Escape("a[1]/{x}*?.pdf"));
            Assert.Equal("a" + new string((char)92, 2) + "b", ExcludeRules.Escape(@"a\b"));
        }

        [Fact]
        public void Filter_Lines()
        {
            var r = R(false, null, "*.tmp", "Temp/", "a/b/");
            var lines = r.ToRcloneFilter(new[] { "x/[1].pdf" });
            Assert.Equal(new List<string>
            {
                "- *.tmp", "- Temp/**", "- /a/b/**", @"- /x/\[1\].pdf"
            }, lines);
        }
    }
}
