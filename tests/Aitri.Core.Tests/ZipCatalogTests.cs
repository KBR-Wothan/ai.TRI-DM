using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    [Collection(LanguageCollection.Name)]
    public class ZipCatalogTests
    {
        public ZipCatalogTests() => L.Init("de");

        static async Task<(ZipCatalogInfo Info, List<ZipItem> Items)> Read(Stream s)
        {
            var items = new List<ZipItem>();
            ZipCatalogInfo info = await ZipCatalog.ReadAsync(s, c => items.AddRange(c), TestContext.Current.CancellationToken);
            return (info, items);
        }

        [Fact]
        public void IsZipName_OnlyZip()
        {
            Assert.True(ZipCatalog.IsZipName("Archiv.zip"));
            Assert.True(ZipCatalog.IsZipName("ARCHIV.ZIP"));
            Assert.False(ZipCatalog.IsZipName("Archiv.7z"));
            Assert.False(ZipCatalog.IsZipName("Archiv.zip.txt"));
        }

        [Fact]
        public async Task Catalog_SubfoldersSizesDates()
        {
            string text = new('x', 5000);
            using MemoryStream ms = ZipFixtures.Make(("Rechnungen/", null), ("Rechnungen/R-1043.pdf", text), ("Rechnungen/2025/R-1100.pdf", "kurz"), ("Notiz.txt", ""));
            var (info, items) = await Read(ms);

            Assert.Equal(4, info.EntryCount);
            Assert.False(info.Zip64);
            Assert.Equal(new[] { 0, 1, 2, 3 }, items.Select(i => i.Index));
            ZipItem dir = items[0];
            Assert.True(dir.IsDir);
            Assert.Equal("Rechnungen/", dir.FullName);
            ZipItem pdf = items[1];
            Assert.False(pdf.IsDir);
            Assert.Equal("Rechnungen/R-1043.pdf", pdf.FullName);
            Assert.Equal(5000, pdf.Size);
            Assert.True(pdf.PackedSize > 0 && pdf.PackedSize < pdf.Size);   // wiederholter Text packt sich gut
            Assert.False(pdf.Encrypted);
            Assert.Equal(5000 + 4, info.SizeTotal);
            Assert.Equal(pdf.PackedSize + items[2].PackedSize + items[3].PackedSize, info.PackedTotal);
            // ZipArchive schreibt die Ortszeit als DOS-Zeit (auf 2 s genau)
            Assert.InRange((pdf.ModifiedUtc - DateTime.UtcNow).TotalMinutes, -5, 5);
        }

        [Fact]
        public async Task Catalog_ExtendedTimestamp_IsUtc_DosTimeIsLocal()
        {
            // 0x5455: Kennzeichen 1 (Änderungszeit), 2025-03-04 05:06:07 UTC
            uint unix = (uint)new DateTimeOffset(2025, 3, 4, 5, 6, 7, TimeSpan.Zero).ToUnixTimeSeconds();
            byte[] ut = ZipFixtures.Extra(0x5455, [.. new byte[] { 1 }, .. BitConverter.GetBytes(unix)]);
            ushort dosDate = (ushort)(((2024 - 1980) << 9) | (6 << 5) | 15), dosTime = (ushort)((10 << 11) | (20 << 5) | (30 / 2));
            using MemoryStream ms = ZipFixtures.Raw(
                new RawEntry(ZipFixtures.Cp437.GetBytes("mit-utc.txt"), Extra: ut, DosDate: dosDate, DosTime: dosTime),
                new RawEntry(ZipFixtures.Cp437.GetBytes("nur-dos.txt"), DosDate: dosDate, DosTime: dosTime));
            var (_, items) = await Read(ms);

            Assert.Equal(new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc), items[0].ModifiedUtc);
            Assert.Equal(new DateTime(2024, 6, 15, 10, 20, 30, DateTimeKind.Local).ToUniversalTime(), items[1].ModifiedUtc);
        }

        [Fact]
        public async Task Catalog_Utf8FlagAndCp437Names()
        {
            using MemoryStream withFlag = ZipFixtures.Make(("Größe.txt", "x"));
            var (_, a) = await Read(withFlag);
            Assert.Equal("Größe.txt", a[0].FullName);
            Assert.True(a[0].Utf8Name);

            // 0x81 ist in Codepage 437 das „ü“, ohne UTF-8-Kennzeichen
            using MemoryStream raw = ZipFixtures.Raw(new RawEntry([(byte)'M', 0x81, (byte)'l', (byte)'l', (byte)'e', (byte)'r', (byte)'.', (byte)'t', (byte)'x', (byte)'t']));
            var (_, b) = await Read(raw);
            Assert.Equal("Müller.txt", b[0].FullName);
            Assert.False(b[0].Utf8Name);

            using MemoryStream cp = ZipFixtures.MakeCp437("Gr\u00FC\u00DFe.txt");   // ü und ß gibt es in Codepage 437
            var (_, c) = await Read(cp);
            Assert.Equal("Gr\u00FC\u00DFe.txt", c[0].FullName);
            Assert.False(c[0].Utf8Name);
        }

        [Fact]
        public async Task Catalog_Zip64_Over65535Entries()
        {
            using MemoryStream ms = ZipFixtures.MakeMany(70000);
            var (info, items) = await Read(ms);
            Assert.True(info.Zip64);
            Assert.Equal(70000, info.EntryCount);
            Assert.Equal(70000, items.Count);
            Assert.Equal("d/e69999.txt", items[^1].FullName);
            Assert.Equal(69999, items[^1].Index);
        }

        [Fact]
        public async Task Catalog_Zip64Extra_LargeSizes()
        {
            byte[] extra = ZipFixtures.Extra(0x0001, [.. BitConverter.GetBytes(6_000_000_000L), .. BitConverter.GetBytes(1_000_000_000L)]);
            using MemoryStream ms = ZipFixtures.Raw(new RawEntry(ZipFixtures.Cp437.GetBytes("gross.bin"), Method: 8, Size: 0xFFFFFFFF, Packed: 0xFFFFFFFF, Extra: extra));
            var (info, items) = await Read(ms);
            Assert.Equal(6_000_000_000L, items[0].Size);
            Assert.Equal(1_000_000_000L, items[0].PackedSize);
            Assert.True(info.Zip64);
            Assert.Equal(6_000_000_000L, info.SizeTotal);
        }

        [Fact]
        public async Task Catalog_EncryptedZipCryptoAndAes_Flagged()
        {
            using MemoryStream ms = ZipFixtures.Raw(
                ZipFixtures.Named("klar.txt", ZipFixtures.Cp437),
                ZipFixtures.Named("zipcrypto.txt", ZipFixtures.Cp437, flags: 1),
                ZipFixtures.Named("aes.txt", ZipFixtures.Cp437, method: 99, extra: ZipFixtures.Extra(0x9901, 2, 0, (byte)'A', (byte)'E', 3, 8, 0)));
            var (_, items) = await Read(ms);
            Assert.Equal(new[] { false, true, true }, items.Select(i => i.Encrypted));
        }

        [Fact]
        public async Task Catalog_Chunked_FirstChunkBeforeEnd()
        {
            using MemoryStream ms = ZipFixtures.MakeMany(100000);
            var sizes = new List<int>();
            long posAtFirst = -1;
            bool doneAtFirst = true;
            Task<ZipCatalogInfo>? task = null;
            task = ZipCatalog.ReadAsync(ms, c =>
            {
                if (sizes.Count == 0) { posAtFirst = ms.Position; doneAtFirst = task?.IsCompleted ?? false; }
                sizes.Add(c.Count);
            }, TestContext.Current.CancellationToken);
            ZipCatalogInfo info = await task;

            Assert.Equal(100000, info.EntryCount);
            Assert.Equal(2000, sizes[0]);
            Assert.Equal(ZipCatalog.ChunkSize, sizes[0]);
            Assert.Equal(50, sizes.Count);
            Assert.Equal(100000, sizes.Sum());
            Assert.False(doneAtFirst);
            Assert.True(posAtFirst < ms.Length / 2, "der erste Block kam erst gegen Ende des Lesens");
        }

        [Fact]
        public async Task Catalog_Corrupt_InvalidDataWithMessage()
        {
            await AssertCorrupt(new MemoryStream());
            await AssertCorrupt(new MemoryStream(new byte[100]));
            await AssertCorrupt(new MemoryStream("Das ist kein Archiv, nur Text, der lang genug ist, um eine Ende-Kennung zu suchen."u8.ToArray()));

            // abgeschnittenes zip: Zentralverzeichnis fehlt
            using MemoryStream good = ZipFixtures.Make(("a.txt", "abc"), ("b.txt", "def"));
            byte[] bytes = good.ToArray();
            await AssertCorrupt(new MemoryStream(bytes, 0, bytes.Length / 2));

            // Kennung des ersten Eintrags im Zentralverzeichnis zerstört
            int cd = bytes.AsSpan().LastIndexOf(new byte[] { 0x50, 0x4b, 0x01, 0x02 });
            bytes[cd + 2] = 9;
            await AssertCorrupt(new MemoryStream(bytes));
        }

        static async Task AssertCorrupt(Stream s)
        {
            InvalidDataException ex = await Assert.ThrowsAsync<InvalidDataException>(() => ZipCatalog.ReadAsync(s, _ => { }, TestContext.Current.CancellationToken));
            Assert.Equal("Das Archiv ist beschädigt oder kein zip-Archiv", ex.Message);
        }

        /// <summary>
        /// Ein Lesefehler (z. B. Netzlaufwerk weg) ist kein beschädigtes Archiv: die Ausnahme kommt unverändert, damit die Meldung „nicht
        /// lesbar“ heißen kann und nicht „beschädigt oder kein zip“.
        /// </summary>
        [Fact]
        public async Task Catalog_ReadError_NotReportedAsCorrupt()
        {
            using MemoryStream good = ZipFixtures.Make(("a.txt", "abc"));
            using var failing = new FailingStream(good.ToArray());
            IOException ex = await Assert.ThrowsAsync<IOException>(() => ZipCatalog.ReadAsync(failing, _ => { }, TestContext.Current.CancellationToken));
            Assert.Equal(FailingStream.Message, ex.Message);
        }

        /// <summary>Was der Empfänger der Blöcke wirft, kommt unverändert an – auch eine ArgumentException wird nicht zu „beschädigt“.</summary>
        [Fact]
        public async Task Catalog_CallbackException_PassesThrough()
        {
            using MemoryStream good = ZipFixtures.Make(("a.txt", "abc"));
            ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(() =>
                ZipCatalog.ReadAsync(good, _ => throw new ArgumentException("Fehler im Empfänger"), TestContext.Current.CancellationToken));
            Assert.Equal("Fehler im Empfänger", ex.Message);
            await Assert.ThrowsAsync<IOException>(() =>
                ZipCatalog.ReadAsync(new MemoryStream(good.ToArray()), _ => throw new IOException("Empfänger nicht lesbar"), TestContext.Current.CancellationToken));
        }

        /// <summary>Ein Strom, dessen Lesen mit einer IOException scheitert (wie ein getrenntes Netzlaufwerk); Länge und Suchen gehen.</summary>
        sealed class FailingStream(byte[] data) : MemoryStream(data)
        {
            public const string Message = "Der Netzwerkpfad wurde nicht gefunden";

            public override int Read(byte[] buffer, int offset, int count) => throw new IOException(Message);

            public override int Read(Span<byte> buffer) => throw new IOException(Message);
        }

        [Fact]
        public async Task Catalog_Cancel()
        {
            using MemoryStream ms = ZipFixtures.MakeMany(10000);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ZipCatalog.ReadAsync(ms, _ => { }, cts.Token));

            // mitten im Lesen (nach dem ersten Block)
            using var cts2 = new CancellationTokenSource();
            int chunks = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ZipCatalog.ReadAsync(ms, _ => { chunks++; cts2.Cancel(); }, cts2.Token));
            Assert.Equal(1, chunks);
        }

        [Fact]
        public async Task Catalog_ArchiveWithComment_StillRead()
        {
            using MemoryStream good = ZipFixtures.Make(("a.txt", "abc"));
            byte[] b = good.ToArray();
            // Kommentarlänge im Ende-Satz setzen und Text anhängen
            b[^2] = 5;
            byte[] withComment = [.. b, .. "Hallo"u8.ToArray()];
            var (info, items) = await Read(new MemoryStream(withComment));
            Assert.Equal(1, info.EntryCount);
            Assert.Equal("a.txt", items[0].FullName);
        }
    }
}
