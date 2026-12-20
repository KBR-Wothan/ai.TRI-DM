using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// U6 (Spec 4.14): Übernahme aus dem CSS ArchiveManager – eigene Abkürzungen aus der ini und der Ideenspeicher. Die Originale bleiben
    /// unverändert; vorhandene Dateien am Ziel bleiben.
    /// </summary>
    public sealed class LegacyImportTests : IDisposable
    {
        readonly string _root = Path.Combine(Path.GetTempPath(), "aitri-legacy-" + Guid.NewGuid().ToString("N"));

        public LegacyImportTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch (IOException) { }
        }

        /// <summary>Eine ini, wie der ArchiveManager sie schreibt (UTF-8 mit BOM, Schlüssel=Wert je Zeile).</summary>
        string Ini(string abbreviations, string off)
        {
            string path = Path.Combine(_root, "CSS ArchiveManager.ini");
            File.WriteAllText(path,
                "Sprache=de\r\nAbkuerzungen=" + abbreviations + "\r\nAbkuerzungenAus=" + off + "\r\nAbkuerzungenGespeichert=1\r\n",
                new UTF8Encoding(true));
            return path;
        }

        [Fact]
        public void ReadAbbreviations_OwnOnly_SkipsOffAndFactory()
        {
            // ab Werk unverändert (Auftragsbestätigung=AB) fällt weg, ab Werk mit anderer Kurzform (Dokumentation=Dok) zählt als eigene;
            // ausgeschaltet (Kaufvertrag: eigene, Lieferschein: auch ab Werk), ohne Kurzform (und) und leere Teile fallen weg
            string ini = Ini("Auftragsbestätigung=AB|Dokumentation=Dok|Mietvertrag=MV|Lieferschein=LS|Kaufvertrag=KV|und=| |Versicherungsschein=VS", "Lieferschein|Kaufvertrag");
            IReadOnlyList<KeyValuePair<string, string>> got = LegacyImport.ReadAbbreviations(ini);
            Assert.Equal(new[] { "Dokumentation=Dok", "Mietvertrag=MV", "Versicherungsschein=VS" }, got.Select(kv => kv.Key + "=" + kv.Value).ToArray());
        }

        [Fact]
        public void ReadAbbreviations_MissingFile_Problem()
        {
            string ini = Path.Combine(_root, "fehlt", "CSS ArchiveManager.ini");
            var e = Assert.ThrowsAny<IOException>(() => LegacyImport.ReadAbbreviations(ini));
            Assert.Contains(ini, e.Message);
        }

        [Fact]
        public void ReadAbbreviations_OriginalUnchanged()
        {
            string ini = Ini("Mietvertrag=MV|Auftragsbestätigung=AB", "");
            var stamp = new DateTime(2024, 3, 1, 12, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(ini, stamp);
            byte[] before = File.ReadAllBytes(ini);
            Assert.Single(LegacyImport.ReadAbbreviations(ini));
            Assert.Equal(before, File.ReadAllBytes(ini));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(ini));
        }

        [Fact]
        public void CopyIdeas_KeepsExisting_CountsBoth()
        {
            string from = Directory.CreateDirectory(Path.Combine(_root, "alt", "Woerter")).FullName;
            string to = Path.Combine(_root, "neu", "Pruefen", "Woerter");
            File.WriteAllText(Path.Combine(from, "a.words"), "alt a");
            File.WriteAllText(Path.Combine(from, "b.words"), "alt b");
            File.WriteAllText(Path.Combine(from, "entscheidungen.txt"), "alt e");
            Directory.CreateDirectory(to);
            File.WriteAllText(Path.Combine(to, "b.words"), "neu b");

            (int copied, int kept) = LegacyImport.CopyIdeas(from, to);
            Assert.Equal((2, 1), (copied, kept));
            Assert.Equal("alt a", File.ReadAllText(Path.Combine(to, "a.words")));
            Assert.Equal("neu b", File.ReadAllText(Path.Combine(to, "b.words")));
            Assert.Equal("alt e", File.ReadAllText(Path.Combine(to, "entscheidungen.txt")));
            Assert.Equal("alt b", File.ReadAllText(Path.Combine(from, "b.words")));   // Original unverändert
            Assert.Equal(3, Directory.GetFiles(from).Length);
            Assert.Equal(3, Directory.GetFiles(to).Length);   // keine Zwischendateien

            Assert.Equal((0, 3), LegacyImport.CopyIdeas(from, to));
        }

        /// <summary>0.8.1 (Review T15 M4): Scheitert eine Datei, nennt die Ausnahme, was bis dahin kopiert war bzw. schon da lag.</summary>
        [Fact]
        public void CopyIdeas_FileFails_CountsSoFar()
        {
            string from = Directory.CreateDirectory(Path.Combine(_root, "alt", "Woerter")).FullName;
            string to = Path.Combine(_root, "neu", "Pruefen", "Woerter");
            foreach (string n in new[] { "a.words", "b.words", "c.words" }) File.WriteAllText(Path.Combine(from, n), "alt " + n);
            Directory.CreateDirectory(to);
            File.WriteAllText(Path.Combine(to, "a.words"), "neu a");
            using (new FileStream(Path.Combine(from, "c.words"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var e = Assert.Throws<IdeasCopyException>(() => LegacyImport.CopyIdeas(from, to));
                int done = Directory.GetFiles(to).Count(f => !f.EndsWith(".tmp", StringComparison.Ordinal));
                Assert.Equal(done, e.Copied + e.Kept);
                Assert.True(done < 3);
                Assert.IsAssignableFrom<IOException>(e);
            }
            (int copied, int kept) = LegacyImport.CopyIdeas(from, to);   // ein neuer Versuch holt den Rest
            Assert.Equal(3, copied + kept);
            Assert.Equal(3, Directory.GetFiles(to).Length);
        }

        [Fact]
        public void CopyIdeas_NoSourceDir_Zero()
        {
            string to = Path.Combine(_root, "neu");
            Assert.Equal((0, 0), LegacyImport.CopyIdeas(Path.Combine(_root, "gibt-es-nicht"), to));
            Assert.False(Directory.Exists(to));
        }

        [Fact]
        public void DefaultIdeasDir_UnderLocalAppData()
        {
            string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CSS ArchiveManager", "Woerter");
            Assert.Equal(expected, LegacyImport.DefaultIdeasDir());
        }
    }
}
