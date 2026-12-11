using System;
using System.Globalization;
using Xunit;

namespace Aitri.Core.Tests
{
    public class FormatTests
    {
        static readonly CultureInfo De = new("de-DE");
        static readonly CultureInfo En = new("en-US");

        [Theory]
        [InlineData(0L, "0 B")]
        [InlineData(999L, "999 B")]
        [InlineData(1023L, "1023 B")]
        [InlineData(1024L, "1,0 KB")]
        [InlineData(1229L, "1,2 KB")]
        [InlineData(1258291L, "1,2 MB")]
        [InlineData(1288490189L, "1,2 GB")]
        [InlineData(1319413953331L, "1,2 TB")]
        public void Size_German(long bytes, string expected) => Assert.Equal(expected, Format.Size(bytes, De));

        [Fact] public void Size_English_UsesPoint() => Assert.Equal("1.2 MB", Format.Size(1258291, En));
        [Fact] public void Size_Negative_IsZero() => Assert.Equal("0 B", Format.Size(-5, De));

        [Fact]
        public void Format_ShortDate_DeAndEn()
        {
            var utc = new DateTime(2026, 12, 9, 14, 2, 0, DateTimeKind.Local).ToUniversalTime();
            Assert.Equal("09.12.26", Format.ShortDate(utc, De));
            Assert.Equal("26-12-09", Format.ShortDate(utc, En));
        }

        [Fact]
        public void Date_German()
        {
            var utc = new DateTime(2026, 12, 9, 14, 2, 0, DateTimeKind.Local).ToUniversalTime();
            Assert.Equal("09.12.2026 14:02", Format.Date(utc, De));
        }

        [Fact]
        public void Date_English_Iso()
        {
            var utc = new DateTime(2026, 12, 9, 14, 2, 0, DateTimeKind.Local).ToUniversalTime();
            Assert.Equal("2026-12-09 14:02", Format.Date(utc, En));
        }
    }
}
