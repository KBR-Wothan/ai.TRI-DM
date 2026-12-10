using System;
using System.Text;
using Xunit;

namespace Aitri.Core.Tests
{
    public class EncodingDetectorTests
    {
        [Fact]
        public void Detect_Bom_Utf8_Utf16()
        {
            Assert.Equal(65001, EncodingDetector.Detect(new byte[] { 0xEF, 0xBB, 0xBF, 0x61 }).CodePage);
            Assert.Equal(1200, EncodingDetector.Detect(new byte[] { 0xFF, 0xFE, 0x61, 0x00 }).CodePage);
            Assert.Equal(1201, EncodingDetector.Detect(new byte[] { 0xFE, 0xFF, 0x00, 0x61 }).CodePage);
        }

        [Fact]
        public void Detect_ValidUtf8_NoBom()
        {
            Assert.Equal(65001, EncodingDetector.Detect(Encoding.UTF8.GetBytes("Grüße aus Köln – schöne Umlaute ä ö ü")).CodePage);
            Assert.Equal(65001, EncodingDetector.Detect("nur ASCII"u8).CodePage);
            Assert.Equal(65001, EncodingDetector.Detect(default).CodePage);
        }

        [Fact]
        public void Detect_ValidUtf8_CutInsideMultibyteChar()
        {
            var bytes = Encoding.UTF8.GetBytes("abcä");       // ä = C3 A4
            Assert.Equal(65001, EncodingDetector.Detect(bytes.AsSpan(0, bytes.Length - 1)).CodePage);
        }

        [Fact]
        public void Detect_Ansi_Umlauts()
        {
            var ansi = EncodingDetector.Windows1252.GetBytes("Müller schreibt über Äpfel für 5 €");
            var enc = EncodingDetector.Detect(ansi);
            Assert.Equal(1252, enc.CodePage);
            Assert.Equal("Müller schreibt über Äpfel für 5 €", enc.GetString(ansi));
        }

        [Fact]
        public void Detect_Utf16_NoBom()
        {
            Assert.Equal(1200, EncodingDetector.Detect(Encoding.Unicode.GetBytes("Das ist ein Text ohne BOM in UTF-16")).CodePage);
            Assert.Equal(1201, EncodingDetector.Detect(Encoding.BigEndianUnicode.GetBytes("Das ist ein Text ohne BOM in UTF-16")).CodePage);
        }

    }
}
