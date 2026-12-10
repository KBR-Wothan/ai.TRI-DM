using System.Linq;
using System.Text;
using Xunit;

namespace Aitri.Core.Tests
{
    public class ViewerKindsTests
    {
        [Fact]
        public void Guess_Kinds()
        {
            foreach (var n in new[] { "a.png", "B.JPG", "c.jpeg", "d.gif", "e.bmp", "f.webp", "g.ICO", @"dir\h.Png" })
                Assert.Equal(ViewerKind.Image, ViewerKinds.Guess(n, "text"u8));

            Assert.Equal(ViewerKind.Text, ViewerKinds.Guess("a.txt", "Hallo Welt\r\nZeile 2\tTab"u8));
            Assert.Equal(ViewerKind.Text, ViewerKinds.Guess("leer.dat", default));
            Assert.Equal(ViewerKind.Text, ViewerKinds.Guess("ansi", EncodingDetector.Windows1252.GetBytes("Müller")));
            Assert.Equal(ViewerKind.Text, ViewerKinds.Guess("u16", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Text")).ToArray()));
            Assert.Equal(ViewerKind.Text, ViewerKinds.Guess("u16", Encoding.BigEndianUnicode.GetBytes("Text ohne BOM, aber UTF-16")));
            Assert.Equal(ViewerKind.Hex, ViewerKinds.Guess("a.exe", new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00 }));
            Assert.Equal(ViewerKind.Hex, ViewerKinds.Guess("a.bin", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }));
        }
    }

}
