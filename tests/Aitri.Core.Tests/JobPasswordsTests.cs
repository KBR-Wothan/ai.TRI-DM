using System.Collections.Generic;
using System.Text.RegularExpressions;
using Xunit;

namespace Aitri.Core.Tests
{
    public class JobPasswordsTests
    {
        [Fact]
        public void Generate_SixGroupsOfFive_AlphabetOnly()
        {
            var seen = new HashSet<string>();
            for (int i = 0; i < 1000; i++)
            {
                string p = JobPasswords.Generate();
                Assert.Matches(new Regex(@"^[A-Z2-9]{5}(-[A-Z2-9]{5}){5}$"), p);
                foreach (char c in p)
                    if (c != '-') Assert.Contains(c, JobPasswords.Alphabet);
                Assert.True(seen.Add(p), "doppeltes Kennwort");
            }
            Assert.Equal(32, JobPasswords.Alphabet.Length);
            Assert.DoesNotContain('I', JobPasswords.Alphabet);
            Assert.DoesNotContain('O', JobPasswords.Alphabet);
            Assert.DoesNotContain('0', JobPasswords.Alphabet);
            Assert.DoesNotContain('1', JobPasswords.Alphabet);
        }

        [Fact]
        public void EntryError_Rules()
        {
            Assert.NotNull(JobPasswords.EntryError("abcdefghij1"));          // 11 Zeichen
            Assert.NotNull(JobPasswords.EntryError(""));
            Assert.NotNull(JobPasswords.EntryError(" abcdefghijk1"));        // Leerzeichen am Anfang
            Assert.NotNull(JobPasswords.EntryError("abcdefghijk1 "));        // … und am Ende
            Assert.NotNull(JobPasswords.EntryError("abcdefghijkä1"));   // Umlaut
            Assert.NotNull(JobPasswords.EntryError("abcdefghijk\u00071"));   // Steuerzeichen
            Assert.NotNull(JobPasswords.EntryError("abcdefghijk\u007f1"));   // DEL
            Assert.Null(JobPasswords.EntryError("abcdefghijk1"));
            Assert.Null(JobPasswords.EntryError("abc def!ghi#1~"));          // Leerzeichen innen und Satzzeichen erlaubt
            Assert.Null(JobPasswords.EntryError(JobPasswords.Generate()));
        }

        [Fact]
        public void EntryError_NeverContainsPassword()
        {
            foreach (string p in new[] { "kurz-geheim", " geheimgeheim1", "geheimgeheimä", "geheimgeheim\u0007" })
            {
                string? e = JobPasswords.EntryError(p);
                Assert.NotNull(e);
                Assert.DoesNotContain("geheim", e);
            }
        }
    }
}
