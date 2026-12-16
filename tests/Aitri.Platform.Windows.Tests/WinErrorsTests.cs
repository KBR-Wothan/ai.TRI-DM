using System;
using System.IO;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>Fehlercodes virtueller Laufwerke (Cloud-Einbindungen) und Zeiten über den offenen Schreibstrom.</summary>
    public class WinErrorsTests
    {
        [Theory]
        [InlineData(1)]      // ERROR_INVALID_FUNCTION „Unzulässige Funktion“
        [InlineData(50)]     // ERROR_NOT_SUPPORTED
        [InlineData(120)]    // ERROR_CALL_NOT_IMPLEMENTED
        public void NotSupportedCodes_MapToNotSupported_WithReadableMessage(int code)
        {
            Assert.Equal(FsError.NotSupported, WinErrors.ToFsError(code));
            FsException e = WinErrors.Make(code, @"Y:\a.txt");
            Assert.Equal(FsError.NotSupported, e.Error);
            Assert.Equal(FsErrors.NotSupportedMessage(code), e.Message);
        }

        [Fact]
        public void InvalidParameter_StaysOther()
        {
            Assert.Equal(FsError.Other, WinErrors.ToFsError(87));
        }

        [Fact]
        public void SetTimes_OnOpenWriteStream_KeepsTimesAfterClose()
        {
            using var d = new TempDir();
            var fs = new WinFileSystem();
            string p = d.P("a.bin");
            var m = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
            var c = new DateTime(2019, 5, 6, 7, 8, 10, DateTimeKind.Utc);
            using (Stream s = fs.Create(p, overwrite: false))
            {
                s.Write(new byte[10_000]);
                Assert.True(fs.SetTimes(s, m, c));
            }
            Assert.Equal(m, File.GetLastWriteTimeUtc(p));
            Assert.Equal(c, File.GetCreationTimeUtc(p));
            Assert.Equal(10_000, new FileInfo(p).Length);
        }
    }
}
