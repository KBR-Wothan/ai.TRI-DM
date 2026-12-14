using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    public class ScanDiffTests
    {
        static ExcludeRules NoRules() { return new ExcludeRules(new string[0], false, null); }

        static IndexEntry E(string rel, long size, long wt, bool online = false)
        {
            return new IndexEntry { Rel = rel, Size = size, WriteTime = wt, Hash = "", Online = online };
        }

        [Fact]
        public void Scan_ListsFiles_WithRelPaths()
        {
            using var d = new TestDir();
            d.Make("a.txt", "1");
            d.Make("sub/b.txt", "22");
            d.Make("sub/deep/c.txt", "333");
            var w = new List<string>();
            var r = SourceScan.Scan(d.Path, "Q", NoRules(), false, new Progress(), w);
            var rels = r.Select(x => x.Rel).OrderBy(x => x).ToList();
            Assert.Equal(new[] { "Q/a.txt", "Q/sub/b.txt", "Q/sub/deep/c.txt" }, rels);
            Assert.Equal(2, r.First(x => x.Rel == "Q/sub/b.txt").Size);
            Assert.All(r, x => Assert.False(x.Online));
            Assert.Empty(w);
        }

        [Fact]
        public void Scan_SkipsExcluded()
        {
            using var d = new TestDir();
            d.Make("a.txt", "1");
            d.Make("skip.tmp", "x");
            d.Make("cache/z.txt", "x");
            var rules = new ExcludeRules(new[] { "*.tmp", "cache/" }, false, null);
            var skipped = new List<string>();
            var r = SourceScan.Scan(d.Path, "Q", rules, false, null, new List<string>(), skipped);
            Assert.Equal(new[] { "Q/a.txt" }, r.Select(x => x.Rel).ToArray());
            Assert.Contains("skip.tmp", skipped);
            Assert.Contains("cache/", skipped);
            Assert.DoesNotContain("cache/z.txt", skipped);
        }

        [Fact]
        public void Scan_MarksPlaceholder_Online()
        {
            var lister = new System.Func<string, List<FsEntry>>(dir => new List<FsEntry>
            {
                new FsEntry { Name = "cloud.docx", Attr = 0x400000, Size = 5, WriteTime = 77 },
                new FsEntry { Name = "local.txt", Attr = 0x20, Size = 3, WriteTime = 88 },
            });
            var skipped = new List<string>();
            var r = SourceScan.Scan(@"C:\fake", "Q", NoRules(), false, null, new List<string>(), skipped, lister);
            var c = r.Single(x => x.Rel == "Q/cloud.docx");
            Assert.True(c.Online);
            Assert.False(r.Single(x => x.Rel == "Q/local.txt").Online);
            Assert.DoesNotContain("cloud.docx", skipped);
        }

        [Fact]
        public void SourceName_Collision()
        {
            Assert.Equal("Fotos", SourceScan.SourceName(@"D:\Daten\Fotos", new string[0]));
            Assert.Equal("Fotos (2)", SourceScan.SourceName(@"E:\Fotos\", new[] { "Fotos" }));
            Assert.Equal("Fotos (3)", SourceScan.SourceName(@"F:\Fotos", new[] { "fotos", "Fotos (2)" }));
        }

        [Fact]
        public void Diff_New_Changed_Deleted()
        {
            var last = new Dictionary<string, IndexEntry>(System.StringComparer.OrdinalIgnoreCase)
            {
                ["Q/same.txt"] = E("Q/same.txt", 1, 10),
                ["Q/size.txt"] = E("Q/size.txt", 1, 10),
                ["Q/time.txt"] = E("Q/time.txt", 1, 10),
                ["Q/gone.txt"] = E("Q/gone.txt", 1, 10),
            };
            var now = new List<IndexEntry>
            {
                E("Q/same.txt", 1, 10), E("Q/size.txt", 2, 10), E("Q/time.txt", 1, 11), E("Q/new.txt", 5, 5),
            };
            var cs = ChangeSet.Diff(last, now);
            Assert.Equal(new[] { "Q/new.txt" }, cs.New.Select(x => x.Rel).ToArray());
            Assert.Equal(new[] { "Q/size.txt", "Q/time.txt" }, cs.Changed.Select(x => x.Rel).OrderBy(x => x).ToArray());
            Assert.Equal(new[] { "Q/gone.txt" }, cs.Deleted.Select(x => x.Rel).ToArray());
            Assert.Equal(new[] { "Q/same.txt" }, cs.Unchanged.Select(x => x.Rel).ToArray());
            Assert.Empty(cs.Online);
        }

        [Fact]
        public void Diff_CaseOnlyRename_IsChanged()
        {
            var last = new Dictionary<string, IndexEntry>(System.StringComparer.OrdinalIgnoreCase)
            {
                ["Q/Rechnung.pdf"] = E("Q/Rechnung.pdf", 1, 10),
            };
            var cs = ChangeSet.Diff(last, new List<IndexEntry> { E("Q/rechnung.pdf", 1, 10) });
            Assert.Single(cs.Changed);
            Assert.Equal("Q/rechnung.pdf", cs.Changed[0].Rel);
            Assert.Empty(cs.New);
            Assert.Empty(cs.Deleted);
            Assert.Empty(cs.Unchanged);
            Assert.Equal("Q/Rechnung.pdf", cs.LastOf("Q/rechnung.pdf").Rel);
            Assert.Null(cs.LastOf("Q/none.pdf"));
        }

        [Fact]
        public void Diff_LastOnline_NowLocal_IsNew()
        {
            // Die Sicherung kannte die Datei nur als Platzhalter, hatte also nie eine Fassung.
            var last = new Dictionary<string, IndexEntry>(System.StringComparer.OrdinalIgnoreCase)
            {
                ["Q/cloud.docx"] = E("Q/cloud.docx", 5, 10, true),
            };
            var cs = ChangeSet.Diff(last, new List<IndexEntry> { E("Q/cloud.docx", 5, 10) });
            Assert.Equal(new[] { "Q/cloud.docx" }, cs.New.Select(x => x.Rel).ToArray());
            Assert.Empty(cs.Unchanged);
            Assert.Empty(cs.Changed);
            Assert.Empty(cs.Deleted);
        }

        [Fact]
        public void Scan_UnreadableSubfolder_IsReported()
        {
            var lister = new System.Func<string, List<FsEntry>>(dir =>
            {
                if (dir == @"C:\fake") return new List<FsEntry>
                {
                    new FsEntry { Name = "a.txt", Attr = 0x20, Size = 1, WriteTime = 1 },
                    new FsEntry { Name = "gesperrt", Attr = 0x10 },
                    new FsEntry { Name = "ok", Attr = 0x10 },
                };
                if (dir == @"C:\fake\ok") return new List<FsEntry>
                {
                    new FsEntry { Name = "zu", Attr = 0x10 },
                };
                return null;    // gesperrt und ok\zu nicht lesbar
            });
            var unreadable = new List<string>();
            var r = SourceScan.Scan(@"C:\fake", "Q", NoRules(), false, null, new List<string>(), null, lister, unreadable);
            Assert.Equal(new[] { "Q/a.txt" }, r.Select(x => x.Rel).ToArray());
            Assert.Equal(new[] { "gesperrt/", "ok/zu/" }, unreadable.OrderBy(x => x, System.StringComparer.Ordinal).ToArray());

            var rootFail = new List<string>();
            SourceScan.Scan(@"C:\fake", "Q", NoRules(), false, null, new List<string>(), null, d => null, rootFail);
            Assert.Equal(new[] { "" }, rootFail.ToArray());
        }

        [Fact]
        public void Diff_Online_KeepsLastEntry_NotDeleted()
        {
            var last = new Dictionary<string, IndexEntry>(System.StringComparer.OrdinalIgnoreCase)
            {
                ["Q/cloud.docx"] = E("Q/cloud.docx", 5, 10),
            };
            var now = new List<IndexEntry> { E("Q/CLOUD.docx", 5, 99, true), E("Q/fresh.docx", 1, 1, true) };
            var cs = ChangeSet.Diff(last, now);
            Assert.Equal(2, cs.Online.Count);
            var kept = cs.Online.Single(x => x.Rel == "Q/cloud.docx");
            Assert.Same(last["Q/cloud.docx"], kept);
            Assert.Equal(10, kept.WriteTime);
            Assert.Equal("", kept.Hash);
            Assert.Empty(cs.Deleted);
            Assert.Empty(cs.New);
            Assert.Empty(cs.Changed);
            Assert.Empty(cs.Unchanged);
        }
    }
}
