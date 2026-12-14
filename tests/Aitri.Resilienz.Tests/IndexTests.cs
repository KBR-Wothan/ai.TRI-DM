using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    public class IndexTests
    {
        const string T1 = "2026-01-01_100000";
        const string T2 = "2026-01-02_100000";
        const string T3 = "2026-01-03_100000";

        static IndexEntry E(string rel, long size, long wt, string hash = "", bool online = false)
        {
            return new IndexEntry { Rel = rel, Size = size, WriteTime = wt, Hash = hash, Online = online };
        }

        static StateIndex State(string stamp, params IndexEntry[] es)
        {
            var s = new StateIndex { Stamp = stamp };
            foreach (var e in es) s.Files[e.Rel] = e;
            return s;
        }

        static MoveRecord M(string stamp, string rel, long size, long wt)
        {
            return new MoveRecord { Stamp = stamp, Rel = rel, Size = size, WriteTime = wt };
        }

        [Fact]
        public void StateIndex_RoundTrip()
        {
            var s = State(T1, E("Q/a.txt", 5, 100, "sha256:ab"), E("Q/ü ö/b[1]#.txt", 0, 7, "", true));
            using var ms = new MemoryStream();
            s.Write(ms);
            Assert.True(ms.CanWrite);
            ms.Position = 0;
            var r = StateIndex.Read(ms);
            Assert.Equal(T1, r.Stamp);
            Assert.Equal(2, r.Files.Count);
            var a = r.Files["q/A.TXT"];
            Assert.Equal(5, a.Size);
            Assert.Equal(100, a.WriteTime);
            Assert.Equal("sha256:ab", a.Hash);
            Assert.False(a.Online);
            var b = r.Files["Q/ü ö/b[1]#.txt"];
            Assert.Equal("", b.Hash);
            Assert.True(b.Online);
        }

        [Fact]
        public void StateIndex_Write_RejectsControlCharsInRel()
        {
            foreach (var bad in new[] { "Q/a\tb", "Q/a\nb", "Q/a\rb" })
            {
                var s = State(T1, E(bad, 1, 1));
                Assert.ThrowsAny<Exception>(() => s.Write(new MemoryStream()));
            }
        }

        [Fact]
        public void StateIndex_Read_RejectsWrongHeader()
        {
            using var ms = new MemoryStream();
            using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionMode.Compress, true))
            {
                var b = Encoding.UTF8.GetBytes("#FALSCH 1\t" + T1 + "\n");
                gz.Write(b, 0, b.Length);
            }
            ms.Position = 0;
            Assert.Throws<InvalidDataException>(() => StateIndex.Read(ms));
        }

        [Fact]
        public void Journal_RoundTrip()
        {
            var recs = new List<MoveRecord> { M(T2, "Q/a.txt", 5, 100), M(T3, "Q/ü b.txt", 9, 200) };
            using var ms = new MemoryStream();
            MoveJournal.Write(ms, recs);
            Assert.True(ms.CanWrite);
            var bytes = ms.ToArray();
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB);
            Assert.StartsWith("#CSAM-VERSCHOBEN 1\n", Encoding.UTF8.GetString(bytes));
            ms.Position = 0;
            var r = MoveJournal.Read(ms);
            Assert.Equal(2, r.Count);
            Assert.Equal(T3, r[1].Stamp);
            Assert.Equal("Q/ü b.txt", r[1].Rel);
            Assert.Equal(9, r[1].Size);
            Assert.Equal(200, r[1].WriteTime);
        }

        [Fact]
        public void Journal_Read_AcceptsCrLf_RejectsWrongHeader()
        {
            var ok = new MemoryStream(Encoding.UTF8.GetBytes("#CSAM-VERSCHOBEN 1\r\n" + T2 + "\tQ/a\t1\t2\r\n"));
            Assert.Single(MoveJournal.Read(ok));
            var bad = new MemoryStream(Encoding.UTF8.GetBytes("#CSAM-STAND 1\n"));
            Assert.Throws<InvalidDataException>(() => MoveJournal.Read(bad));
        }

        [Fact]
        public void Locate_Unchanged_IsCurrent()
        {
            var s = State(T1, E("Q/a.txt", 5, 100));
            Assert.Equal("aktuell/Q/a.txt", TimeTravel.Locate(s, "Q/a.txt", new MoveRecord[0]));
        }

        [Fact]
        public void Locate_ChangedLater_IsVersionFolder()
        {
            var s = State(T1, E("Q/a.txt", 5, 100));
            var j = new[] { M(T2, "Q/a.txt", 5, 100) };
            Assert.Equal("versionen/" + T2 + "/Q/a.txt", TimeTravel.Locate(s, "Q/a.txt", j));
        }

        [Fact]
        public void Locate_IgnoresForeignVersion()
        {
            var s = State(T1, E("Q/a.txt", 5, 100));
            var foreign = new[] { M(T2, "Q/a.txt", 6, 100), M(T2, "Q/a.txt", 5, 101) };
            Assert.Equal("aktuell/Q/a.txt", TimeTravel.Locate(s, "Q/a.txt", foreign));
            var mixed = new[] { M(T2, "Q/a.txt", 6, 100), M(T3, "Q/a.txt", 5, 100) };
            Assert.Equal("versionen/" + T3 + "/Q/a.txt", TimeTravel.Locate(s, "Q/a.txt", mixed));
        }

        [Fact]
        public void Locate_IgnoresEntriesNotAfterState()
        {
            var s = State(T2, E("Q/a.txt", 5, 100));
            var j = new[] { M(T1, "Q/a.txt", 5, 100), M(T2, "Q/a.txt", 5, 100) };
            Assert.Equal("aktuell/Q/a.txt", TimeTravel.Locate(s, "Q/a.txt", j));
        }

        [Fact]
        public void Locate_PicksEarliestMatching()
        {
            var s = State(T1, E("Q/a.txt", 5, 100));
            var j = new[] { M(T3, "Q/a.txt", 5, 100), M(T2, "q/A.TXT", 5, 100) };
            Assert.Equal("versionen/" + T2 + "/q/A.TXT", TimeTravel.Locate(s, "Q/a.txt", j));
        }

        [Fact]
        public void Locate_NotInState_ReturnsNull()
        {
            var s = State(T1, E("Q/a.txt", 5, 100));
            Assert.Null(TimeTravel.Locate(s, "Q/zzz.txt", new[] { M(T2, "Q/zzz.txt", 5, 100) }));
        }
    }
}
