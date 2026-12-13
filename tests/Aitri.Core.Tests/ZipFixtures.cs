using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Aitri.Core.Tests
{
    /// <summary>Ein von Hand gebauter Eintrag (nur für Kopfzeilen-Tests; die Daten sind Nullbytes in der gepackten Größe).</summary>
    public sealed record RawEntry(byte[] Name, ushort Flags = 0, ushort Method = 0, uint Size = 0, uint Packed = 0, ushort DosTime = 0, ushort DosDate = 0x21, byte[]? Extra = null);

    /// <summary>Erzeugt Testarchive zur Laufzeit; nichts Binäres im Repository.</summary>
    public static class ZipFixtures
    {
        public static readonly Encoding Cp437 = CodePagesEncodingProvider.Instance.GetEncoding(437)!;

        /// <summary>Archiv mit ZipArchive: name, Inhalt (null = Ordnereintrag, Name endet auf "/").</summary>
        public static MemoryStream Make(params (string Name, string? Content)[] entries)
        {
            var ms = new MemoryStream();
            using (var za = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                foreach (var (name, content) in entries)
                {
                    ZipArchiveEntry e = za.CreateEntry(name, CompressionLevel.Optimal);
                    if (content != null) { using var w = new StreamWriter(e.Open(), new UTF8Encoding(false)); w.Write(content); }
                }
            }
            ms.Position = 0;
            return ms;
        }

        /// <summary>count leere, unkomprimierte Einträge "d/e{n}.txt" (viele Einträge schnell).</summary>
        public static MemoryStream MakeMany(int count)
        {
            var ms = new MemoryStream();
            using (var za = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                for (int i = 0; i < count; i++) za.CreateEntry("d/e" + i + ".txt", CompressionLevel.NoCompression);
            }
            ms.Position = 0;
            return ms;
        }

        /// <summary>Archiv mit Namen in Codepage 437 (ohne UTF-8-Kennzeichen).</summary>
        public static MemoryStream MakeCp437(params string[] names)
        {
            var ms = new MemoryStream();
            using (var za = new ZipArchive(ms, ZipArchiveMode.Create, true, Cp437))
            {
                foreach (string n in names) za.CreateEntry(n, CompressionLevel.NoCompression);
            }
            ms.Position = 0;
            return ms;
        }

        public static byte[] Extra(ushort id, params byte[] data)
        {
            var b = new List<byte>();
            b.AddRange(BitConverter.GetBytes(id));
            b.AddRange(BitConverter.GetBytes((ushort)data.Length));
            b.AddRange(data);
            return b.ToArray();
        }

        public static byte[] Concat(params byte[][] parts)
        {
            var b = new List<byte>();
            foreach (byte[] p in parts) b.AddRange(p);
            return b.ToArray();
        }

        /// <summary>Archiv aus Kopfzeilen von Hand (ohne zip64-Ende).</summary>
        public static MemoryStream Raw(params RawEntry[] entries)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            var offsets = new List<uint>();
            foreach (RawEntry e in entries)
            {
                offsets.Add((uint)ms.Position);
                byte[] extra = e.Extra ?? [];
                w.Write(0x04034b50u); w.Write((ushort)20); w.Write(e.Flags); w.Write(e.Method); w.Write(e.DosTime); w.Write(e.DosDate);
                w.Write(0u); w.Write(e.Packed); w.Write(e.Size); w.Write((ushort)e.Name.Length); w.Write((ushort)0);
                w.Write(e.Name);
                w.Write(new byte[e.Packed == 0xFFFFFFFF ? 0 : e.Packed]);
            }
            uint cdStart = (uint)ms.Position;
            for (int i = 0; i < entries.Length; i++)
            {
                RawEntry e = entries[i];
                byte[] extra = e.Extra ?? [];
                w.Write(0x02014b50u); w.Write((ushort)20); w.Write((ushort)20); w.Write(e.Flags); w.Write(e.Method); w.Write(e.DosTime); w.Write(e.DosDate);
                w.Write(0u); w.Write(e.Packed); w.Write(e.Size); w.Write((ushort)e.Name.Length); w.Write((ushort)extra.Length); w.Write((ushort)0);
                w.Write((ushort)0); w.Write((ushort)0); w.Write(0u); w.Write(offsets[i]);
                w.Write(e.Name); w.Write(extra);
            }
            uint cdSize = (uint)ms.Position - cdStart;
            w.Write(0x06054b50u); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)entries.Length); w.Write((ushort)entries.Length);
            w.Write(cdSize); w.Write(cdStart); w.Write((ushort)0);
            w.Flush();
            ms.Position = 0;
            return ms;
        }

        public static RawEntry Named(string name, Encoding enc, ushort flags = 0, ushort method = 0, byte[]? extra = null)
            => new(enc.GetBytes(name), flags, method, Extra: extra);
    }
}
