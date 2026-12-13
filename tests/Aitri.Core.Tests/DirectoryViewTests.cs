using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    public class DirectoryViewTests
    {
        static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

        static FileEntry F(string name, long size = 0, bool hidden = false, int day = 1)
            => new() { Name = name, Kind = EntryKind.File, Size = size, IsHidden = hidden, ModifiedUtc = new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc) };

        static FileEntry D(string name) => new() { Name = name, Kind = EntryKind.Directory };

        static DirectoryView Make(bool parent, params FileEntry[] entries)
        {
            var v = new DirectoryView(Cmp);
            v.SetEntries(entries, parent);
            return v;
        }

        static string[] Names(DirectoryView v) => v.Visible.Select(i => i.Entry.Name).ToArray();

        [Fact]
        public void Sort_DirsFirst_ThenNatural()
        {
            var v = Make(false, F("b"), F("Datei 10"), F("Datei 2"), D("z"));
            Assert.Equal(new[] { "z", "b", "Datei 2", "Datei 10" }, Names(v));
        }

        [Fact]
        public void ParentRow_IsAlwaysFirst()
        {
            var v = Make(true, F("a"), D("z"));
            Assert.Equal(new[] { "..", "z", "a" }, Names(v));
            Assert.True(v.Visible[0].IsParent);
        }

        [Fact]
        public void SetSort_SameKeyTwice_Descending_DirsStayOnTop()
        {
            var v = Make(true, F("a", 5), F("b", 9), F("c", 1), D("d1"), D("d2"));
            v.SetSort(SortKey.Size);
            Assert.False(v.Descending);
            Assert.Equal(new[] { "..", "d1", "d2", "c", "a", "b" }, Names(v));
            v.SetSort(SortKey.Size);
            Assert.True(v.Descending);
            Assert.Equal(new[] { "..", "d1", "d2", "b", "a", "c" }, Names(v));
            v.SetSort(SortKey.Name);
            Assert.False(v.Descending);
            v.SetSort(SortKey.Name);
            Assert.Equal(new[] { "..", "d2", "d1", "c", "b", "a" }, Names(v));
        }

        [Fact]
        public void Sort_EqualValue_FallsBackToName()
        {
            var v = Make(false, F("b", 1), F("a", 1), F("c", 0));
            v.SetSort(SortKey.Size);
            Assert.Equal(new[] { "c", "a", "b" }, Names(v));
        }

        [Fact]
        public void Sort_ByExt_ThenName()
        {
            var v = Make(false, F("b.txt"), F("a.pdf"), F("a.txt"), F("noext"));
            v.SetSort(SortKey.Ext);
            Assert.Equal(new[] { "noext", "a.pdf", "a.txt", "b.txt" }, Names(v));
        }

        [Fact]
        public void Sort_ByModified()
        {
            var v = Make(false, F("a", day: 3), F("b", day: 1), F("c", day: 2));
            v.SetSort(SortKey.Modified);
            Assert.Equal(new[] { "b", "c", "a" }, Names(v));
        }

        [Fact]
        public void Filter_Substring_CaseInsensitive_KeepsParentRow()
        {
            var v = Make(true, F("Rechnung.pdf"), F("notiz.txt"), D("RECHTS"));
            v.SetFilter("rech");
            Assert.Equal(new[] { "..", "RECHTS", "Rechnung.pdf" }, Names(v));
            Assert.Equal("rech", v.Filter);
            v.SetFilter("");
            Assert.Equal(4, v.Visible.Count);
        }

        [Fact]
        public void Marks_SurviveSortAndFilter()
        {
            var v = Make(false, F("a.txt", 10), F("b.pdf", 20), F("c.txt", 30));
            v.Cursor = 1; v.ToggleMark();
            v.SetSort(SortKey.Size);
            v.SetSort(SortKey.Size);
            Assert.True(v.Visible.Single(i => i.Entry.Name == "b.pdf").Marked);
            v.SetFilter("txt");
            Assert.Equal(2, v.Visible.Count);
            var s = v.Summary();
            Assert.Equal(1, s.Marked);
            Assert.Equal(20, s.MarkedBytes);
            Assert.DoesNotContain(v.MarkedOrCurrent(), i => i.Entry.Name == "b.pdf");
            v.SetFilter("");
            Assert.True(v.Visible.Single(i => i.Entry.Name == "b.pdf").Marked);
        }

        [Fact]
        public void MarkPattern_StarPdf_MarksOnlyPdfs()
        {
            var v = Make(true, F("a.pdf"), F("b.DOCX"), F("c.txt"), D("x.pdf"));
            v.MarkPattern("*.pdf;*.docx", true);
            Assert.Equal(new[] { "a.pdf", "b.DOCX" }, v.MarkedOrCurrent().Select(i => i.Entry.Name).OrderBy(n => n).ToArray());
            v.MarkPattern("*.pdf", false);
            Assert.Equal(new[] { "b.DOCX" }, v.MarkedOrCurrent().Select(i => i.Entry.Name).ToArray());
        }

        [Fact]
        public void InvertMarks_SkipsParent()
        {
            var v = Make(true, F("a"), F("b"));
            v.Cursor = 1; v.ToggleMark();
            v.InvertMarks();
            Assert.False(v.Visible[0].Marked);
            Assert.False(v.Visible[1].Marked);
            Assert.True(v.Visible[2].Marked);
            v.MarkAll();
            Assert.False(v.Visible[0].Marked);
            Assert.Equal(2, v.Summary().Marked);
            v.UnmarkAll();
            Assert.Equal(0, v.Summary().Marked);
        }

        [Fact]
        public void ToggleMark_OnParent_DoesNothing()
        {
            var v = Make(true, F("a"));
            v.Cursor = 0; v.ToggleMark();
            Assert.False(v.Visible[0].Marked);
        }

        [Fact]
        public void MarkedOrCurrent_NoMarks_ReturnsCurrentWithoutParent()
        {
            var v = Make(true, F("a"), F("b"));
            Assert.Empty(v.MarkedOrCurrent());
            v.Cursor = 2;
            Assert.Equal("b", v.MarkedOrCurrent().Single().Entry.Name);
        }

        [Fact]
        public void SetEntries_Refresh_KeepsCursorByName()
        {
            var v = Make(true, F("a"), F("b"), F("c"));
            v.Cursor = 3; // c
            v.ToggleMark();
            v.SetEntries(new[] { F("0"), F("a"), F("b"), F("c") }, true);
            Assert.Equal("c", v.Current!.Entry.Name);
            Assert.True(v.Current.Marked);
        }

        [Fact]
        public void SetEntries_CursorNameGone_ClampsCursor()
        {
            var v = Make(false, F("a"), F("b"), F("c"));
            v.Cursor = 2;
            v.SetEntries(new[] { F("a") }, false);
            Assert.Equal(0, v.Cursor);
            v.SetEntries(Array.Empty<FileEntry>(), false);
            Assert.Null(v.Current);
        }

        [Fact]
        public void AddEntries_MergesSortedAndKeepsCursor()
        {
            var v = new DirectoryView(Cmp);
            v.SetEntries(new[] { F("b"), F("d") }, true);
            v.Cursor = 2; // d
            v.AddEntries(new[] { F("c"), D("x"), F("a") });
            Assert.Equal(new[] { "..", "x", "a", "b", "c", "d" }, Names(v));
            Assert.Equal("d", v.Current!.Entry.Name);
        }

        [Fact]
        public void Apply_DeletedCurrent_CursorMovesToNeighbour()
        {
            var v = Make(true, F("a"), F("b"), F("c"));
            v.Cursor = 2; // b
            v.Apply(new[] { new DirChange(DirChangeKind.Deleted, "b", null) }, _ => null);
            Assert.Equal(new[] { "..", "a", "c" }, Names(v));
            Assert.Equal("c", v.Current!.Entry.Name);
            v.Cursor = 2;
            v.Apply(new[] { new DirChange(DirChangeKind.Deleted, "c", null) }, _ => null);
            Assert.Equal("a", v.Current!.Entry.Name);
        }

        [Fact]
        public void Apply_CreatedChangedRenamed_UpdateListAndKeepMark()
        {
            var v = Make(false, F("a", 1), F("b", 2));
            v.Cursor = 1; v.ToggleMark(); // b marked
            var stat = new Dictionary<string, FileEntry> { ["n"] = F("n", 7), ["a"] = F("a", 99), ["b2"] = F("b2", 2) };
            v.Apply(new[]
            {
                new DirChange(DirChangeKind.Created, "n", null),
                new DirChange(DirChangeKind.Changed, "a", null),
                new DirChange(DirChangeKind.Renamed, "b2", "b"),
                new DirChange(DirChangeKind.Overflow, "", null),
            }, n => stat.GetValueOrDefault(n));
            Assert.Equal(new[] { "a", "b2", "n" }, Names(v));
            Assert.Equal(99, v.Visible[0].Entry.Size);
            Assert.True(v.Visible[1].Marked);
        }

        [Fact]
        public void Apply_CreatedButGone_IsIgnored()
        {
            var v = Make(false, F("a"));
            v.Apply(new[] { new DirChange(DirChangeKind.Created, "x", null) }, _ => null);
            Assert.Equal(new[] { "a" }, Names(v));
        }

        [Fact]
        public void Apply_Renamed_CursorFollowsItemToNewPosition()
        {
            var v = Make(false, F("a"), F("b"), F("c"));
            v.Cursor = 0; // a
            v.Apply(new[] { new DirChange(DirChangeKind.Renamed, "z", "a") }, n => n == "z" ? F("z") : null);
            Assert.Equal(new[] { "b", "c", "z" }, Names(v));
            Assert.Equal("z", v.Current!.Entry.Name);
            Assert.Equal(2, v.Cursor);
        }

        [Fact]
        public void AddEntries_ExistingNameWithNewSize_KeepsSortedAndMark()
        {
            var v = Make(false, F("a", 1), F("b", 2), F("c", 3));
            v.SetSort(SortKey.Size);
            v.Cursor = 0; v.ToggleMark(); // a marked
            v.AddEntries(new[] { F("a", 10), F("d", 5) });
            Assert.Equal(new[] { "b", "c", "d", "a" }, Names(v));
            Assert.True(v.Visible[3].Marked);
            Assert.Equal("a", v.Current!.Entry.Name);
        }

        [Fact]
        public void Hidden_OnlyWithShowHidden()
        {
            var sys = F("sys"); sys.IsSystem = true;
            var v = Make(false, F("a"), F(".h", hidden: true), sys);
            Assert.Equal(new[] { "a" }, Names(v));
            Assert.Equal(1, v.Summary().Total);
            v.ShowHidden = true;
            Assert.Equal(3, v.Visible.Count);
            Assert.Equal(3, v.Summary().Total);
        }

        [Fact]
        public void DirectoryView_UnfilteredCount_ExcludesParentAndRespectsHidden()
        {
            var v = Make(true, F("abc"), F("abd"), F("x"), F(".h", hidden: true));
            Assert.Equal(3, v.UnfilteredCount);
            Assert.Equal(4, v.AllCount);
            Assert.False(v.IsFiltered);
            v.SetFilter("ab");
            Assert.True(v.IsFiltered);
            Assert.Equal(2, v.ShownCount);
            Assert.Equal(3, v.UnfilteredCount);
            Assert.Equal(v.UnfilteredCount, v.Summary().Total);   // Summary().Total = Versteckt-Regel allein, nicht ShownCount
            v.ClearFilters();
            v.ShowHidden = true;
            Assert.Equal(4, v.UnfilteredCount);
            Assert.Equal(4, v.ShownCount);
        }

        /// <summary>Die Zahl ist zwischengespeichert: sie stimmt nach jedem Filterwechsel und nach Einfügen und Entfernen von Einträgen.</summary>
        [Fact]
        public void DirectoryView_UnfilteredCount_FollowsFilterAndChanges()
        {
            var v = Make(true, F("abc"), F("abd"), F("x"), F(".h", hidden: true));
            v.SetFilter("ab");
            Assert.Equal(3, v.UnfilteredCount);
            v.SetCriteria(new FilterCriteria(new[] { "pdf" }, null, null, null, null, null, null));
            Assert.Equal(0, v.ShownCount);
            Assert.Equal(3, v.UnfilteredCount);

            // eingefügt (sichtbar und versteckt), während der Filter steht
            var hidden = F(".h2", hidden: true);
            v.Apply(new[] { new DirChange(DirChangeKind.Created, "neu.pdf", null), new DirChange(DirChangeKind.Created, ".h2", null) },
                n => n == "neu.pdf" ? F("neu.pdf") : n == ".h2" ? hidden : null);
            Assert.Equal(4, v.UnfilteredCount);
            v.AddEntries(new[] { F("zwei.pdf") });
            Assert.Equal(5, v.UnfilteredCount);

            // entfernt; umbenannt zählt einmal
            v.Apply(new[] { new DirChange(DirChangeKind.Deleted, "x", null) }, _ => null);
            Assert.Equal(4, v.UnfilteredCount);
            v.Apply(new[] { new DirChange(DirChangeKind.Renamed, "abz", "abc") }, n => n == "abz" ? F("abz") : null);
            Assert.Equal(4, v.UnfilteredCount);

            // Filter weg, Versteckte an, neu geladen
            v.ClearFilters();
            Assert.Equal(4, v.UnfilteredCount);
            v.ShowHidden = true;
            Assert.Equal(6, v.UnfilteredCount);
            v.SetEntries(new[] { F("a"), F("b") }, true);
            Assert.Equal(2, v.UnfilteredCount);
            v.SetSort(SortKey.Size);
            Assert.Equal(2, v.UnfilteredCount);
        }

        [Fact]
        public void FindPrefix_WrapsAround()
        {
            var v = Make(true, F("alpha"), F("beta"), F("Alfred"));
            // Sortiert: .., Alfred, alpha, beta
            Assert.Equal(1, v.FindPrefix("al", 0));
            Assert.Equal(2, v.FindPrefix("al", 2));
            Assert.Equal(1, v.FindPrefix("al", 3)); // läuft um
            Assert.Equal(3, v.FindPrefix("b", 0));
            Assert.Equal(-1, v.FindPrefix("x", 0));
            Assert.Equal(-1, v.FindPrefix(".", 0)); // ".." zählt nicht
        }

        [Fact]
        public void Summary_CountsMarkedBytes_FilesOnly()
        {
            var v = Make(true, F("a", 100), F("b", 50), D("d"));
            v.MarkAll();
            var s = v.Summary();
            Assert.Equal(3, s.Marked);
            Assert.Equal(3, s.Total);
            Assert.Equal(150, s.MarkedBytes);
        }

        [Fact]
        public void Cursor_IsClamped()
        {
            var v = Make(false, F("a"), F("b"));
            v.Cursor = 99;
            Assert.Equal(1, v.Cursor);
            v.Cursor = -4;
            Assert.Equal(0, v.Cursor);
        }

        [Fact]
        public void Perf_100k_SortAndFilter_Under200ms()
        {
            var rnd = new Random(1);
            var entries = new List<FileEntry>(100_000);
            for (int i = 0; i < 100_000; i++)
                entries.Add(i % 50 == 0 ? D("Ordner " + i) : F("Datei " + i + ".txt", rnd.Next(1000)));
            var v = new DirectoryView(Cmp);
            v.SetEntries(entries, true);
#if DEBUG
            const int limit = 600;
#else
            const int limit = 200;
#endif
            var sw = Stopwatch.StartNew();
            v.SetSort(SortKey.Size);
            long sort = sw.ElapsedMilliseconds;
            sw.Restart();
            v.SetFilter("7");
            long filter = sw.ElapsedMilliseconds;
            Assert.True(sort < limit, $"Sortieren {sort} ms");
            Assert.True(filter < limit, $"Filtern {filter} ms");
            Assert.True(v.Visible.Count > 1);
        }
    }

    public class NaturalComparerTests
    {
        static int C(string a, string b) => Math.Sign(new NaturalComparer().Compare(a, b));

        [Fact] public void Numbers_CompareNumerically() => Assert.Equal(-1, C("Datei 2", "Datei 10"));
        [Fact] public void IgnoresCase() => Assert.Equal(0, C("ABC", "abc"));
        [Fact] public void Prefix_IsSmaller() => Assert.Equal(-1, C("a", "a1"));
        [Fact] public void LeadingZeros_DoNotChangeOrderOfValue() => Assert.Equal(-1, C("a02", "a10"));
        [Fact] public void Null_IsSmallest() => Assert.Equal(-1, C(null!, "a"));

        /// <summary>
        /// Der Sortierschlüssel (flache Ansicht, Prüfung Task 15) ordnet ordinal verglichen genau wie der natürliche Vergleich – für jedes Paar aus
        /// Namen mit Ziffern, führenden Nullen, Groß/Klein, Umlauten, Satzzeichen, Trennzeichen (U+0001) und Präfixen.
        /// </summary>
        [Fact]
        public void SortKey_OrdinalOrder_SameAsCompare()
        {
            string[] names =
            [
                "", "a", "A", "a1", "a01", "a001", "a0", "a00", "a00b", "a0b", "a2", "a10", "a10b", "a9z", "a 2", "a-2", "a_2", "a.2", "Datei 2",
                "Datei 10", "datei 010", "R-1043.pdf", "R-1043 (2).pdf", "R-104.pdf", "r-1043.PDF", "Ärger", "ärger", "Zebra", "zebra1", "1", "01",
                "10", "9", "007", "7", "0", "00", "x\u0001y", "x\u0001", "x\u00011", "xy", "x!", "x~", "x9", "x:", "x/", "Ω", "ω2", "2026-11-03",
                "2026-1-3", "IMG_0101.jpg", "IMG_101.jpg", "IMG_0101a.jpg", "99999999999999999999", "100000000000000000000",
            ];
            var cmp = new NaturalComparer();
            foreach (string a in names)
                foreach (string b in names)
                    Assert.True(Math.Sign(cmp.Compare(a, b)) == Math.Sign(string.CompareOrdinal(NaturalComparer.SortKey(a), NaturalComparer.SortKey(b))),
                        $"„{a}“ gegen „{b}“");
        }
    }
}

