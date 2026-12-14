using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Prüfsummen (Konzept 5.3): Hash, Zeilenformat des sha256sum und Lesen von Dateien anderer Werkzeuge (CRLF, BOM, UTF-16, Leerzeilen,
    /// Kommentare, Leerzeichen im Namen, Großbuchstaben-Hex). Reine Zeichenketten und Speicherströme, ohne Dateisystem.
    /// </summary>
    public sealed class ChecksumFormatTests
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        const string Sha256Abc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        const string Md5Abc = "900150983cd24fb0d6963f7d28e17f72";
        const string Sha1Abc = "a9993e364706816aba3e25717850c26c9cd0d89d";
        const string Sha256Empty = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

        static string HashOf(string text, HashKind k) => ChecksumFormat.Hash(new MemoryStream(Encoding.ASCII.GetBytes(text)), k, null, Ct);

        [Fact]
        public void Hash_KnownVectors()
        {
            Assert.Equal(Sha256Abc, HashOf("abc", HashKind.Sha256));
            Assert.Equal(Md5Abc, HashOf("abc", HashKind.Md5));
            Assert.Equal(Sha1Abc, HashOf("abc", HashKind.Sha1));
            Assert.Equal(Sha256Empty, HashOf("", HashKind.Sha256));
        }

        /// <summary>Gestreamt in Stücken von 1 MB: die gemeldeten Bytes ergeben die Länge; ein abgebrochener Token bricht ab.</summary>
        [Fact]
        public void Hash_Streams_ReportsBytes_Cancels()
        {
            byte[] data = TempTree.Random(2 * 1024 * 1024 + 123, 7);
            var chunks = new System.Collections.Generic.List<long>();
            string hex = ChecksumFormat.Hash(new MemoryStream(data), HashKind.Sha256, chunks.Add, Ct);
            Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant(), hex);
            Assert.Equal(data.Length, chunks.Sum());
            Assert.True(chunks.Count >= 3 && chunks.All(c => c <= 1024 * 1024), string.Join(",", chunks));

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() => ChecksumFormat.Hash(new MemoryStream(data), HashKind.Sha256, null, cts.Token));
        }

        [Fact]
        public void CommonFileName_FolderDriveShare()
        {
            Assert.Equal("Musterstadt.sha256", ChecksumFormat.CommonFileName(@"D:\Archiv\Musterstadt", HashKind.Sha256));
            Assert.Equal("D.md5", ChecksumFormat.CommonFileName(@"D:\", HashKind.Md5));
            Assert.Equal("freigabe.sha1", ChecksumFormat.CommonFileName(@"\\server\freigabe\", HashKind.Sha1));
        }

        [Fact]
        public void Line_Format_LowerHexTwoSpacesSlash()
        {
            Assert.Equal(Sha256Abc + "  Rechnungen/R-1043.pdf", ChecksumFormat.Line(Sha256Abc.ToUpperInvariant(), @"Rechnungen\R-1043.pdf"));
            Assert.Equal(Md5Abc + "  Notiz mit Leerzeichen.txt", ChecksumFormat.Line(Md5Abc, "Notiz mit Leerzeichen.txt"));
        }

        [Fact]
        public void KindOf_ExtensionThenLength()
        {
            Assert.Equal(HashKind.Sha256, ChecksumFormat.KindOf("Musterstadt.sha256", null));
            Assert.Equal(HashKind.Md5, ChecksumFormat.KindOf("R-1043.pdf.MD5", Sha256Abc));       // die Endung geht vor der Länge
            Assert.Equal(HashKind.Sha1, ChecksumFormat.KindOf("liste.sha1", ""));
            Assert.Equal(HashKind.Sha256, ChecksumFormat.KindOf("SUMS.txt", Sha256Abc));
            Assert.Equal(HashKind.Md5, ChecksumFormat.KindOf("SUMS.txt", Md5Abc));
            Assert.Equal(HashKind.Sha1, ChecksumFormat.KindOf("SUMS", Sha1Abc));
            Assert.Null(ChecksumFormat.KindOf("SUMS.txt", "abcd"));
            Assert.Null(ChecksumFormat.KindOf("SUMS.txt", null));
            Assert.Equal(".sha256", ChecksumFormat.Extension(HashKind.Sha256));
            Assert.Equal(".md5", ChecksumFormat.Extension(HashKind.Md5));
            Assert.Equal(".sha1", ChecksumFormat.Extension(HashKind.Sha1));
            Assert.True(ChecksumFormat.IsChecksumFile("a.sha256"));
            Assert.True(ChecksumFormat.IsChecksumFile("A.MD5"));
            Assert.True(ChecksumFormat.IsChecksumFile("x.pdf.sha1"));
            Assert.False(ChecksumFormat.IsChecksumFile("sha256"));
            Assert.False(ChecksumFormat.IsChecksumFile("a.sha256.txt"));
            Assert.False(ChecksumFormat.IsChecksumFile("a.zip"));
        }

        [Fact]
        public void Parse_StarBinary_BackslashSeparator()
        {
            string text = Sha256Abc + " *Rechnungen\\R-1043.pdf\n" + Sha256Abc + "  Notiz.txt\n" + Sha256Abc + " ./unter/x.txt\n";
            var lines = ChecksumFormat.Parse(text, out var bad);
            Assert.Empty(bad);
            Assert.Equal(new[]
            {
                new ChecksumLine(Sha256Abc, "Rechnungen/R-1043.pdf", true),
                new ChecksumLine(Sha256Abc, "Notiz.txt", false),
                new ChecksumLine(Sha256Abc, "unter/x.txt", false),
            }, lines);
        }

        /// <summary>
        /// Review Focus 3: Dateien anderer Werkzeuge – UTF-8 mit BOM und CRLF, UTF-16 mit BOM, Leerzeilen, #-Kommentare, Leerzeichen im Namen,
        /// Großbuchstaben-Hex: richtig gelesen, nichts fälschlich unlesbar.
        /// </summary>
        [Fact]
        public void Parse_ForeignFiles_CrlfBomUtf16BlankCommentSpacesUpperHex()
        {
            string body = "# erstellt mit einem anderen Werkzeug\r\n\r\n"
                + Sha256Abc.ToUpperInvariant() + "  Rechnungen\\R 1043 (final).pdf\r\n"
                + "   \r\n"
                + "  # eingerückter Kommentar\r\n"
                + Sha256Abc + " *Größe.txt\r\n";
            ChecksumLine[] expected =
            [
                new(Sha256Abc, "Rechnungen/R 1043 (final).pdf", false),
                new(Sha256Abc, "Größe.txt", true),
            ];

            byte[] utf8Bom = [.. new byte[] { 0xEF, 0xBB, 0xBF }, .. Encoding.UTF8.GetBytes(body)];
            byte[] utf16 = [.. new byte[] { 0xFF, 0xFE }, .. Encoding.Unicode.GetBytes(body)];
            byte[] utf16Be = [.. new byte[] { 0xFE, 0xFF }, .. Encoding.BigEndianUnicode.GetBytes(body)];
            byte[] utf8Plain = Encoding.UTF8.GetBytes(body);
            byte[] lf = Encoding.UTF8.GetBytes(body.Replace("\r\n", "\n"));
            byte[] cr = Encoding.UTF8.GetBytes(body.Replace("\r\n", "\r"));
            foreach (byte[] file in new[] { utf8Bom, utf16, utf16Be, utf8Plain, lf, cr })
            {
                var lines = ChecksumFormat.Parse(ChecksumFormat.Decode(file), out var bad);
                Assert.Empty(bad);
                Assert.Equal(expected, lines);
            }

            // ein BOM, der als Zeichen im Text stehen blieb, stört die erste Zeile nicht
            Assert.Equal(expected, ChecksumFormat.Parse("\uFEFF" + body, out var bad2));
            Assert.Empty(bad2);
            Assert.Equal(HashKind.Sha256, ChecksumFormat.KindOf("SUMS.txt", expected[0].Hex));   // klein geschrieben: die Länge zählt
        }

        /// <summary>Feindliche Dateien: eine Riesenzeile wird nicht kopiert, eine Flut unlesbarer Zeilen wird genau gezählt, aber nur 100 einzeln genannt.</summary>
        [Fact]
        public void Parse_GiantLine_And_BadLineFlood_Bounded()
        {
            string text = Sha256Abc + "  gut.txt\n" + new string('x', 5_000_000) + "\n" + string.Concat(Enumerable.Repeat("x\n", 10_000));
            var lines = ChecksumFormat.Parse(text, out var bad, out int total);
            Assert.Equal("gut.txt", Assert.Single(lines).Path);
            Assert.Equal(10_001, total);
            Assert.Equal(ChecksumFormat.MaxReportedBadLines, bad.Count);
            Assert.Equal(new[] { 2, 3, 4 }, bad.Take(3));
            Assert.Equal(1, ChecksumFormat.Parse(Sha256Abc + "  " + new string('a', ChecksumFormat.MaxLineLength), out _, out int one).Count + one);
        }

        [Fact]
        public void Parse_BadLines_Counted()
        {
            string text = Sha256Abc + "  gut.txt\n"                  // 1
                + "das ist keine Prüfsumme\n"                         // 2
                + "\n"                                                // 3 (leer: übergangen)
                + "zz" + Sha256Abc[2..] + "  hex.txt\n"               // 4: kein Hex
                + Sha256Abc + "\n"                                    // 5: kein Name
                + Sha256Abc[..30] + "  kurz.txt\n"                   // 6: falsche Länge
                + Sha256Abc + "  zweite.txt";                         // 7: ohne Zeilenende
            var lines = ChecksumFormat.Parse(text, out var bad);
            Assert.Equal(new[] { "gut.txt", "zweite.txt" }, lines.Select(l => l.Path));
            Assert.Equal(new[] { 2, 4, 5, 6 }, bad);
        }
    }
}
