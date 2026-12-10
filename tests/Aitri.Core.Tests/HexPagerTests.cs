using System.IO;
using Xunit;

namespace Aitri.Core.Tests
{
    public class HexPagerTests
    {
        [Fact]
        public void Hex_Rows_Format()
        {
            var data = new byte[20];
            for (var i = 0; i < data.Length; i++) data[i] = (byte)i;
            data[0] = (byte)'A'; data[1] = (byte)'z';      // druckbar; Rest 02..13 nicht
            var pager = new HexPager(() => new MemoryStream(data));
            Assert.Equal(20, pager.Length);

            var rows = pager.ReadRows(0, 5);
            Assert.Equal(2, rows.Count);
            Assert.Equal("00000000  41 7A 02 03 04 05 06 07  08 09 0A 0B 0C 0D 0E 0F  Az..............", rows[0]);
            // letzte Zeile kürzer: Hex aufgefüllt, ASCII-Spalte bündig
            Assert.Equal("00000010  10 11 12 13" + new string(' ', 48 - 11) + "  ....", rows[1]);
            Assert.Equal(rows[0].IndexOf("Az", System.StringComparison.Ordinal), rows[1].IndexOf("....", System.StringComparison.Ordinal));
        }

        [Fact]
        public void Hex_Rows_OnlyRequestedRange_AndPrintable()
        {
            var data = new byte[100];
            for (var i = 0; i < data.Length; i++) data[i] = (byte)('a' + i % 26);
            var pager = new HexPager(() => new MemoryStream(data));
            var rows = pager.ReadRows(2, 2);
            Assert.Equal(2, rows.Count);
            Assert.StartsWith("00000020  ", rows[0]);
            Assert.StartsWith("00000030  ", rows[1]);
            Assert.EndsWith("  " + System.Text.Encoding.ASCII.GetString(data, 32, 16), rows[0]);
            Assert.Empty(pager.ReadRows(7, 3));
            Assert.Single(pager.ReadRows(6, 10));       // Zeile 6 = Byte 96..99
        }

        [Fact]
        public void Hex_Locked_ThrowsInUse()
        {
            var ex = Assert.Throws<FsException>(() => new HexPager(() => throw new FsException(FsError.InUse, "x", "gesperrt")));
            Assert.Equal(FsError.InUse, ex.Error);
        }
    }
}
