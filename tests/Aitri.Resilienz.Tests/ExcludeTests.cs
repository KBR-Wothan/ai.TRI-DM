using System.Collections.Generic;
using Xunit;

namespace Aitri.Resilienz.Tests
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
                "- *.tmp", "- *.tmp/**", "- Temp/**", "- /a/b/**", @"- /x/\[1\].pdf"
            }, lines);
        }

        [Fact]
        public void Filter_ExactDirs_GetStarStar_TrailingSpaceKept()
        {
            // Ordner (mit '/' am Ende) samt Inhalt; Leerraum am Zeilenende entfernte rclone sonst
            var r = R(false, null);
            Assert.Equal(new List<string>
            {
                "- /sub/dir/**", @"- /x\[1\]/**", "- /a b[ ]", "- /c[ ][ ]", "- /d e"
            }, r.ToRcloneFilter(new[] { "sub/dir/", "x[1]/", "a b ", "c  ", "d e" }));
        }

        [Fact]
        public void Filter_Escapes_Brackets_And_Collapses_Stars()
        {
            var r = R(false, null, "Bericht[1].pdf", "a**b");
            Assert.Equal(new List<string>
            {
                @"- Bericht\[1\].pdf", @"- Bericht\[1\].pdf/**", "- a*b", "- a*b/**"
            }, r.ToRcloneFilter(null));
            Assert.True(r.Matches("axxb", false, @"C:\q\axxb"));
        }

        [Fact]
        public void Filter_Agrees_With_Matches_Using_Rclone()
        {
            string exe = System.IO.Path.Combine(TestEnv.RepoRoot, "tools", "rclone.exe");
            if (!System.IO.File.Exists(exe)) return;   // rclone nicht geladen: nichts zu vergleichen
            using var src = new TestDir();
            using var work = new TestDir();
            var files = new[]
            {
                "x.tmp/in.txt", "y.TMP", "node_modules/m.js", "a/b/c.txt", "a/b.txt", "d/a/b/k.txt",
                "Temp/t.txt", "d/Temp/z.txt", "Temp", "keep.txt", "Bericht[1].pdf", "Bericht1.pdf",
                "{x}.txt", "x.txt", "q/a1b.txt"
            };
            // "Temp" als Datei kollidiert mit dem Ordner Temp; deshalb unter anderem Namen ablegen
            var rels = new List<string>();
            foreach (var f in files) { if (f == "Temp") continue; src.Make(f, "x"); rels.Add(f); }
            src.Make("sub/Temp", "x"); rels.Add("sub/Temp");

            var r = R(false, null, "*.tmp", "node_modules", "a/b", "Temp/", "Bericht[1].pdf", "{x}.txt", "a*1b.txt");
            string filter = System.IO.Path.Combine(work.Path, "f.txt");
            System.IO.File.WriteAllLines(filter, r.ToRcloneFilter(null));
            var res = TestDir.RunProcess(exe, "lsf -R --files-only --ignore-case --config NUL --filter-from \"" + filter + "\" \"" + src.Path + "\"");
            Assert.Equal(0, res.ExitCode);

            var listed = new SortedSet<string>();
            foreach (var l in res.StdOut.Split('\n'))
                if (l.Trim().Length > 0) listed.Add(l.Trim().Replace('\\', '/'));
            var expected = new SortedSet<string>();
            foreach (var rel in rels)
                if (!r.Matches(rel, false, System.IO.Path.Combine(src.Path, rel.Replace('/', '\\')))) expected.Add(rel);
            Assert.Equal(expected, listed);
            Assert.Contains("Bericht1.pdf", listed);
            Assert.DoesNotContain("x.tmp/in.txt", listed);
        }
    }
}
