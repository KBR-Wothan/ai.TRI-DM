using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    public class TextPagerTests
    {
        static TextPager Pager(byte[] data, Encoding enc, int max = 4096) => new(() => new MemoryStream(data), enc, max);

        static async Task<TextPager> Indexed(byte[] data, Encoding enc, int max = 4096)
        {
            var p = Pager(data, enc, max);
            await p.IndexAsync(null, CancellationToken.None);
            return p;
        }

        static string[] All(TextPager p) => p.ReadLines(0, (int)p.KnownLines + 5).ToArray();

        [Fact]
        public async Task Pager_ReadLines_Middle_Exact()
        {
            var sb = new StringBuilder();
            for (var i = 0; i < 1000; i++) sb.Append("Zeile ").Append(i).Append('\n');
            using var p = await Indexed(Encoding.UTF8.GetBytes(sb.ToString()), Encoding.UTF8);

            Assert.True(p.IndexComplete);
            Assert.Equal(1000, p.KnownLines);
            Assert.Equal(new[] { "Zeile 500", "Zeile 501", "Zeile 502" }, p.ReadLines(500, 3));
            Assert.Equal(new[] { "Zeile 63", "Zeile 64", "Zeile 65" }, p.ReadLines(63, 3));     // über eine Indexgrenze
            Assert.Equal(new[] { "Zeile 998", "Zeile 999" }, p.ReadLines(998, 10));               // gekürzt am Ende
            Assert.Empty(p.ReadLines(1000, 5));
            Assert.Equal("Zeile 0", p.ReadLines(0, 1).Single());
        }

        [Fact]
        public async Task Pager_LineBreaks_CrLf_Lf_Cr_EmptyLines_NoTrailingEmptyLine()
        {
            using var p = await Indexed(Encoding.UTF8.GetBytes("a\r\nb\rc\nd\n\ne\r\n\r\nf\n"), Encoding.UTF8);
            Assert.Equal(new[] { "a", "b", "c", "d", "", "e", "", "f" }, All(p));
            using var q = await Indexed(Encoding.UTF8.GetBytes("ohne Umbruch"), Encoding.UTF8);
            Assert.Equal(new[] { "ohne Umbruch" }, All(q));
            using var r = await Indexed(Array.Empty<byte>(), Encoding.UTF8);
            Assert.Equal(0, r.KnownLines);
            Assert.True(r.IndexComplete);
        }

        [Fact]
        public async Task Pager_Bom_NotPartOfFirstLine_Utf8_Utf16()
        {
            foreach (var enc in new Encoding[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
            {
                var bytes = enc.GetPreamble().Concat(enc.GetBytes("erste\r\nzweite äöü\n😀 dritte")).ToArray();
                using var p = await Indexed(bytes, enc);
                Assert.Equal(new[] { "erste", "zweite äöü", "😀 dritte" }, All(p));
            }
        }

        [Fact]
        public async Task Pager_Utf16_LinebreakIsTwoByteUnit()
        {
            // 0x0A als zweites Byte eines anderen Zeichens (U+0A41) darf kein Umbruch sein; U+010A (0A im ersten Byte bei BE) ebenso
            var text = "x\u0A41y\u010Az\nende";
            using var le = await Indexed(Encoding.Unicode.GetBytes(text), Encoding.Unicode);
            Assert.Equal(new[] { "x\u0A41y\u010Az", "ende" }, All(le));
            using var be = await Indexed(Encoding.BigEndianUnicode.GetBytes(text), Encoding.BigEndianUnicode);
            Assert.Equal(new[] { "x\u0A41y\u010Az", "ende" }, All(be));
        }

        [Fact]
        public async Task Pager_Windows1252_Umlauts()
        {
            var enc = EncodingDetector.Windows1252;
            using var p = await Indexed(enc.GetBytes("Müller\r\nÄpfel €\n"), enc);
            Assert.Equal(new[] { "Müller", "Äpfel €" }, All(p));
        }

        [Fact]
        public async Task Pager_NoNewlines_SplitsAt4096()
        {
            using var p = await Indexed(Encoding.ASCII.GetBytes(new string('a', 10000)), Encoding.UTF8);
            var lines = All(p);
            Assert.Equal(new[] { 4096, 4096, 1808 }, lines.Select(l => l.Length).ToArray());
            Assert.Equal(new string('a', 10000), string.Concat(lines));
        }

        [Fact]
        public async Task Pager_Split_NeverInsideMultibyteOrSurrogate()
        {
            var text = string.Concat(Enumerable.Repeat("ä😀€", 500));      // 2-, 4- und 3-Byte-Zeichen, 4 UTF-16-Zeichen je Gruppe
            foreach (var enc in new Encoding[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
            foreach (var max in new[] { 1, 2, 3, 5, 7, 4096 })
            {
                using var p = await Indexed(enc.GetBytes(text), enc, max);
                var lines = All(p);
                Assert.Equal(text, string.Concat(lines));
                foreach (var l in lines)
                {
                    Assert.DoesNotContain('\uFFFD', l);
                    Assert.True(l.Length <= Math.Max(max, 2));   // ein Ersatzpaar zählt ganz, auch wenn max = 1
                    Assert.False(char.IsLowSurrogate(l[0]) || char.IsHighSurrogate(l[^1]));
                }
            }
        }

        [Fact]
        public async Task Pager_CrLfAcrossChunkBoundary()
        {
            // Zeilen so lang, dass \r und \n an der 1-MB-Grenze des Indexlaufs getrennt landen
            var sb = new StringBuilder();
            sb.Append('x', (1 << 20) - 1).Append("\r\nzweite\r\ndritte");
            using var p = await Indexed(Encoding.ASCII.GetBytes(sb.ToString()), Encoding.ASCII, 1 << 21);
            var lines = All(p);
            Assert.Equal(3, lines.Length);
            Assert.Equal("zweite", lines[1]);
            Assert.Equal("dritte", lines[2]);
        }

        [Fact]
        public async Task Pager_IndexStepwise_ReadBeforeComplete()
        {
            var sb = new StringBuilder();
            for (var i = 0; i < 300_000; i++) sb.Append("Zeile ").Append(i).Append('\n');
            var data = Encoding.ASCII.GetBytes(sb.ToString());
            Assert.True(data.Length > 2 * (1 << 20));

            var gate = new ManualResetEventSlim(false);
            var first = true;
            using var p = new TextPager(() =>
            {
                var s = new MemoryStream(data);
                if (!first) return s;
                first = false;
                return new GatedStream(s, 1 << 20, gate);       // der Indexlauf bekommt nur das erste MB, dann wartet er
            }, Encoding.ASCII);

            var index = p.IndexAsync(null, CancellationToken.None);
            var sw = Stopwatch.StartNew();
            while (p.KnownLines == 0 && sw.Elapsed < TimeSpan.FromSeconds(20)) await Task.Delay(10, TestContext.Current.CancellationToken);

            Assert.True(p.KnownLines > 1000);
            Assert.False(p.IndexComplete);
            var known = p.KnownLines;
            Assert.Equal(new[] { "Zeile 10", "Zeile 11", "Zeile 12" }, p.ReadLines(10, 3));
            Assert.Equal($"Zeile {known - 1}", p.ReadLines(known - 1, 5).Single());      // gekürzt auf die bekannten Zeilen

            gate.Set();
            await index;
            Assert.True(p.IndexComplete);
            Assert.Equal(300_000, p.KnownLines);
            Assert.Equal("Zeile 299999", p.ReadLines(299_999, 1).Single());
        }

        [Fact]
        public async Task Find_NextHit_CaseOptions()
        {
            var sb = new StringBuilder();
            for (var i = 0; i < 5000; i++) sb.Append(i == 100 ? "der Hund" : i == 3000 ? "ein HUND hier" : "nichts").Append('\n');
            using var p = await Indexed(Encoding.UTF8.GetBytes(sb.ToString()), Encoding.UTF8);

            Assert.Equal(100, await p.FindAsync("hund", 0, false, CancellationToken.None));
            Assert.Equal(3000, await p.FindAsync("hund", 101, false, CancellationToken.None));
            Assert.Equal(3000, await p.FindAsync("HUND", 0, true, CancellationToken.None));
            Assert.Equal(100, await p.FindAsync("Hund", 0, true, CancellationToken.None));
            Assert.Equal(100, await p.FindAsync("Hund", 100, true, CancellationToken.None));     // fromLine zählt mit
            Assert.Null(await p.FindAsync("hund", 3001, false, CancellationToken.None));
            Assert.Null(await p.FindAsync("gibtesnicht", 0, false, CancellationToken.None));
            Assert.Null(await p.FindAsync("", 0, false, CancellationToken.None));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => p.FindAsync("hund", 0, false, new CancellationToken(true)));
        }


        static byte[] NumberedLines(int count)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < count; i++) sb.Append("Zeile ").Append(i).Append('\n');
            return Encoding.ASCII.GetBytes(sb.ToString());
        }

        [Fact]
        public async Task Index_AdaptiveStride_BoundedAndReadLinesStaysExact()
        {
            var data = NumberedLines(100_000);
            using var p = new TextPager(() => new MemoryStream(data), Encoding.ASCII, 4096, maxCheckpoints: 16);
            await p.IndexAsync(null, CancellationToken.None);
            Assert.Equal(100_000, p.KnownLines);
            Assert.True(p.IndexBytes <= 16 * sizeof(long), $"IndexBytes {p.IndexBytes}");
            foreach (var first in new long[] { 0, 1, 63, 64, 65, 999, 12_345, 50_000, 77_777, 99_998 })
            {
                var lines = p.ReadLines(first, 3);
                Assert.Equal(Enumerable.Range((int)first, (int)Math.Min(3, 100_000 - first)).Select(i => $"Zeile {i}"), lines);
            }
        }

        [Fact]
        public async Task Index_AdaptiveStride_ManyEmptyLines_Bounded()
        {
            var data = new byte[3_000_000];
            Array.Fill(data, (byte)'\n');
            using var p = new TextPager(() => new MemoryStream(data), Encoding.ASCII, 4096, maxCheckpoints: 1000);
            await p.IndexAsync(null, CancellationToken.None);
            Assert.Equal(3_000_000, p.KnownLines);
            Assert.True(p.IndexBytes <= 1000 * sizeof(long));
            Assert.Equal(new[] { "", "" }, p.ReadLines(2_999_998, 5));
        }

        /// <summary>
        /// Freigeben, während Index und Suche laufen: beide enden mit <see cref="ObjectDisposedException"/>. Die Suche startet erst, wenn der
        /// Index Zeilen kennt – so hält sicher der Index den angehaltenen Strom (den zuerst geöffneten) und die Suche wartet auf ihn; startete
        /// sie gleichzeitig, bekäme manchmal sie den angehaltenen Strom, und der Index liefe vor dem Freigeben durch.
        /// </summary>
        [Fact]
        public async Task Dispose_DuringIndexAndFind_EndsCleanly()
        {
            var data = NumberedLines(300_000);
            var gate = new ManualResetEventSlim(false);
            var first = true;
            var p = new TextPager(() =>
            {
                var s = new MemoryStream(data);
                if (!first) return s;
                first = false;
                return new GatedStream(s, 1 << 20, gate);
            }, Encoding.ASCII);
            var index = p.IndexAsync(null, CancellationToken.None);
            var sw = Stopwatch.StartNew();
            while (p.KnownLines == 0 && sw.Elapsed < TimeSpan.FromSeconds(20)) await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.True(p.KnownLines > 0);
            Assert.False(p.IndexComplete);                                   // der Index steht am angehaltenen Strom
            var find = p.FindAsync("nichtda", 0, true, CancellationToken.None);

            p.Dispose();
            gate.Set();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => index);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => find);
            Assert.Throws<ObjectDisposedException>(() => p.ReadLines(0, 1));
        }

        [Fact]
        public async Task Find_WaitsForIndex_NotFoundOnlyAfterIndexComplete()
        {
            var data = NumberedLines(300_000);
            Assert.True(data.Length > 2 * (1 << 20));
            var gate = new ManualResetEventSlim(false);
            var first = true;
            using var p = new TextPager(() =>
            {
                var s = new MemoryStream(data);
                if (!first) return s;
                first = false;
                return new GatedStream(s, 1 << 20, gate);
            }, Encoding.ASCII);
            var index = p.IndexAsync(null, CancellationToken.None);
            var sw = Stopwatch.StartNew();
            while (p.KnownLines == 0 && sw.Elapsed < TimeSpan.FromSeconds(20)) await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.False(p.IndexComplete);

            var hit = p.FindAsync("Zeile 299999", 0, true, CancellationToken.None);      // liegt hinter dem bisher indizierten Teil
            var miss = p.FindAsync("gibtesnicht", 0, true, CancellationToken.None);
            using var cts = new CancellationTokenSource();
            var cancelled = p.FindAsync("gibtesnicht", 0, true, cts.Token);
            await Task.Delay(150, TestContext.Current.CancellationToken);
            Assert.False(hit.IsCompleted);
            Assert.False(miss.IsCompleted);                                             // noch nicht "nicht gefunden"
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);

            gate.Set();
            await index;
            Assert.Equal(299_999, await hit);
            Assert.Null(await miss);
        }

        [Fact]
        public async Task Find_WithoutRunningIndex_Throws_NotHanging()
        {
            using var p = Pager(NumberedLines(10), Encoding.ASCII);
            await Assert.ThrowsAsync<InvalidOperationException>(() => p.FindAsync("x", 0, true, CancellationToken.None));
        }
        [Fact]
        public async Task Locked_ThrowsInUse()
        {
            Stream Locked() => throw new FsException(FsError.InUse, "datei.txt", "gesperrt");
            using var p = new TextPager(Locked, Encoding.UTF8);
            var ex = await Assert.ThrowsAsync<FsException>(() => p.IndexAsync(null, CancellationToken.None));
            Assert.Equal(FsError.InUse, ex.Error);
            Assert.False(p.IndexComplete);
            Assert.Equal(FsError.InUse, Assert.Throws<FsException>(() => p.ReadLines(0, 1)).Error);
            var ex2 = await Assert.ThrowsAsync<FsException>(() => p.FindAsync("a", 0, false, CancellationToken.None));
            Assert.Equal(FsError.InUse, ex2.Error);
        }

        [Fact]
        public async Task Pager_LargeFile_1_5GB_MemoryBounded()
        {
            const long lines = 15_000_000;       // 100 Byte je Zeile = 1,5 GB, nur erzeugt, nie auf der Platte
            var length = lines * GeneratedStream.LineBytes;
            var sw = Stopwatch.StartNew();

            using var p = new TextPager(() => new GeneratedStream(length), Encoding.UTF8);
            long reported = 0;
            await p.IndexAsync(new Progress<long>(v => Interlocked.Exchange(ref reported, v)), CancellationToken.None);

            Assert.True(p.IndexComplete);
            Assert.Equal(lines, p.KnownLines);
            Assert.True(p.IndexBytes < 64L * 1024 * 1024, $"Index {p.IndexBytes / 1024 / 1024} MB");
            Assert.Equal(GeneratedStream.Line(7_654_321), p.ReadLines(7_654_321, 1).Single());
            Assert.Equal(new[] { GeneratedStream.Line(14_999_998), GeneratedStream.Line(14_999_999) }, p.ReadLines(14_999_998, 10));
            Assert.Equal(7_654_321, await p.FindAsync(GeneratedStream.Line(7_654_321), 7_000_000, true, CancellationToken.None));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), $"Laufzeit {sw.Elapsed}");
        }

        [Fact]
        public async Task Pager_LargeFile_Cancel_Works()
        {
            var length = 15_000_000L * GeneratedStream.LineBytes;
            using var p = new TextPager(() => new GeneratedStream(length), Encoding.UTF8);
            using var cts = new CancellationTokenSource();
            var sw = Stopwatch.StartNew();
            var t = p.IndexAsync(null, cts.Token);
            while (p.KnownLines == 0 && sw.Elapsed < TimeSpan.FromSeconds(20)) await Task.Delay(5, TestContext.Current.CancellationToken);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t);
            Assert.False(p.IndexComplete);
            Assert.True(p.KnownLines > 0 && p.KnownLines < 15_000_000);
            Assert.Equal(GeneratedStream.Line(5), p.ReadLines(5, 1).Single());     // bis dahin Gefundenes bleibt lesbar
        }

        [Fact]
        public async Task Pager_LargeFile_SingleLineWithoutBreaks_StaysBounded()
        {
            const long length = 600L * 1024 * 1024;       // 600 MB ohne einen Umbruch
            using var p = new TextPager(() => new GeneratedStream(length, noBreaks: true), Encoding.UTF8);
            await p.IndexAsync(null, CancellationToken.None);
            Assert.Equal((length + 4095) / 4096, p.KnownLines);
            Assert.True(p.IndexBytes < 64L * 1024 * 1024);
            var l = p.ReadLines(100_000, 2);
            Assert.All(l, s => Assert.Equal(4096, s.Length));
        }
    }

    /// <summary>Lesbarer, suchbarer Stream ohne Speicher dahinter: Zeile n hat genau 100 Byte ("Zeile 0000000007 xxx…\n").</summary>
    sealed class GeneratedStream : Stream
    {
        public const int LineBytes = 100;
        readonly long _length;
        readonly bool _noBreaks;
        long _pos;

        public GeneratedStream(long length, bool noBreaks = false) { _length = length; _noBreaks = noBreaks; }

        /// <summary>Inhalt der Zeile n ohne Zeilenende.</summary>
        public static string Line(long n)
        {
            Span<byte> b = stackalloc byte[LineBytes];
            Fill(b, n, false);
            return Encoding.ASCII.GetString(b[..(LineBytes - 1)]);
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var n = (int)Math.Min(buffer.Length, _length - _pos);
            if (n <= 0) return 0;
            var written = 0;
            Span<byte> line = stackalloc byte[LineBytes];
            while (written < n)
            {
                var idx = _pos / LineBytes;
                var inLine = (int)(_pos % LineBytes);
                Fill(line, idx, _noBreaks);
                var take = Math.Min(LineBytes - inLine, n - written);
                line.Slice(inLine, take).CopyTo(buffer[written..]);
                written += take; _pos += take;
            }
            return n;
        }

        static void Fill(Span<byte> b, long n, bool noBreaks)
        {
            b.Fill((byte)'x');
            "Zeile "u8.CopyTo(b);
            for (var i = 15; i >= 6; i--) { b[i] = (byte)('0' + n % 10); n /= 10; }
            b[16] = (byte)' ';
            b[LineBytes - 1] = noBreaks ? (byte)'y' : (byte)'\n';
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _pos; set => _pos = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin)
        {
            _pos = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _pos + offset, _ => _length + offset };
            return _pos;
        }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Reicht höchstens bis <c>limit</c> Byte durch und blockiert dahinter, bis das Tor geöffnet wird.</summary>
    sealed class GatedStream(Stream inner, long limit, ManualResetEventSlim gate) : Stream
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!gate.IsSet && inner.Position >= limit) gate.Wait(TimeSpan.FromSeconds(30));
            if (!gate.IsSet) count = (int)Math.Min(count, limit - inner.Position);
            return inner.Read(buffer, offset, count);
        }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}
