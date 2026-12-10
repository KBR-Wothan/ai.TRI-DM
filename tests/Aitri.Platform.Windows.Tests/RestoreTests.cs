using System;
using System.IO;
using System.Text;
using System.Threading;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>
    /// Zurückholen aus dem echten Papierkorb des Laufwerks, auf dem der Temp-Ordner liegt. Testelemente heißen aitri-test-&lt;guid&gt;;
    /// was ein Test dort zurücklässt (etwa nach einem Fehlschlag), holt <see cref="Purge"/> zurück und löscht es endgültig.
    /// </summary>
    public class RestoreTests
    {
        readonly WinShell shell = new();

        static string NewName(string ext = ".txt") => "aitri-test-" + Guid.NewGuid().ToString("N") + ext;

        [Fact]
        public void Restore_RecycledFile_BackAtOriginalPath()
        {
            using var t = new TempDir();
            string f = t.P(NewName());
            try
            {
                File.WriteAllText(f, "Inhalt äöü");
                DateTime before = DateTime.UtcNow;
                Assert.Empty(shell.Recycle(new[] { f }));
                Assert.False(File.Exists(f));

                Assert.Null(shell.RestoreFromRecycleBin(f, before));
                Assert.Equal("Inhalt äöü", File.ReadAllText(f));

                // nichts mehr davon im Papierkorb: ein zweites Zurückholen findet nichts
                File.Delete(f);
                Assert.Equal(FsError.NotFound, shell.RestoreFromRecycleBin(f, before)?.Error);
            }
            finally { Purge(f); }
        }

        [Fact]
        public void Restore_RecycledFolder_BackWithContents()
        {
            using var t = new TempDir();
            string d = t.P(NewName(""));
            try
            {
                Directory.CreateDirectory(Path.Combine(d, "unter"));
                File.WriteAllText(Path.Combine(d, "unter", "a.txt"), "a");
                File.WriteAllText(Path.Combine(d, "b.txt"), "b");
                DateTime before = DateTime.UtcNow;
                Assert.Empty(shell.Recycle(new[] { d }));
                Assert.False(Directory.Exists(d));

                Assert.Null(shell.RestoreFromRecycleBin(d, before));
                Assert.Equal("a", File.ReadAllText(Path.Combine(d, "unter", "a.txt")));
                Assert.Equal("b", File.ReadAllText(Path.Combine(d, "b.txt")));
            }
            finally { Purge(d); }
        }

        [Fact]
        public void Restore_OriginalPathOccupied_Fails_NothingOverwritten()
        {
            using var t = new TempDir();
            string f = t.P(NewName());
            try
            {
                File.WriteAllText(f, "alt");
                DateTime before = DateTime.UtcNow;
                Assert.Empty(shell.Recycle(new[] { f }));
                File.WriteAllText(f, "neu");

                RecycleFailure? r = shell.RestoreFromRecycleBin(f, before);
                Assert.NotNull(r);
                Assert.Equal(FsError.AlreadyExists, r!.Error);
                Assert.Equal(f, r.Path);
                Assert.False(string.IsNullOrEmpty(r.Message));
                Assert.Equal("neu", File.ReadAllText(f));

                // das alte Element liegt weiter im Papierkorb: ist der Platz frei, kommt es zurück
                File.Delete(f);
                Assert.Null(shell.RestoreFromRecycleBin(f, before));
                Assert.Equal("alt", File.ReadAllText(f));
            }
            finally { Purge(f); }
        }

        [Fact]
        public void Restore_OriginalPathOccupiedByFolder_Fails_FolderUntouched()
        {
            using var t = new TempDir();
            string f = t.P(NewName());
            try
            {
                File.WriteAllText(f, "alt");
                DateTime before = DateTime.UtcNow;
                Assert.Empty(shell.Recycle(new[] { f }));
                Directory.CreateDirectory(f);
                File.WriteAllText(Path.Combine(f, "drin.txt"), "x");

                Assert.Equal(FsError.AlreadyExists, shell.RestoreFromRecycleBin(f, before)?.Error);
                Assert.Equal("x", File.ReadAllText(Path.Combine(f, "drin.txt")));
            }
            finally { Purge(f); }
        }

        [Fact]
        public void Restore_Unknown_ReturnsNotFound()
        {
            using var t = new TempDir();
            string f = t.P(NewName());
            RecycleFailure? r = shell.RestoreFromRecycleBin(f, DateTime.UtcNow.AddMinutes(-1));
            Assert.NotNull(r);
            Assert.Equal(FsError.NotFound, r!.Error);
            Assert.Equal(f, r.Path);
            Assert.False(string.IsNullOrEmpty(r.Message));
            Assert.False(File.Exists(f));
        }

        [Fact]
        public void Restore_SamePathRecycledTwice_TakesYoungest_AndOnlyAfterTheTime()
        {
            using var t = new TempDir();
            string f = t.P(NewName());
            try
            {
                File.WriteAllText(f, "1");
                DateTime first = DateTime.UtcNow;
                Assert.Empty(shell.Recycle(new[] { f }));
                Thread.Sleep(50);
                File.WriteAllText(f, "2");
                Assert.Empty(shell.Recycle(new[] { f }));

                // gelöscht vor dem Zeitpunkt (mehr als 5 s Spielraum): zählt nicht
                Assert.Equal(FsError.NotFound, shell.RestoreFromRecycleBin(f, DateTime.UtcNow.AddSeconds(30))?.Error);
                // innerhalb des Spielraums (z. B. Uhr des Aufrufers etwas voraus): das jüngste
                Assert.Null(shell.RestoreFromRecycleBin(f, DateTime.UtcNow.AddSeconds(3)));
                Assert.Equal("2", File.ReadAllText(f));

                File.Delete(f);
                Assert.Null(shell.RestoreFromRecycleBin(f, first));
                Assert.Equal("1", File.ReadAllText(f));
            }
            finally { Purge(f); }
        }

        [Fact]
        public void ParseInfo_Version2_PathAndTime()
        {
            DateTime when = new(2026, 12, 10, 8, 30, 15, DateTimeKind.Utc);
            string path = @"C:\Ordner mit Leerzeichen\äöü.txt";
            var info = WinRecycleBin.ParseInfo(InfoV2(path, when));
            Assert.NotNull(info);
            Assert.Equal(path, info!.Value.Path);
            Assert.Equal(when, info.Value.DeletedUtc);
            Assert.Equal(DateTimeKind.Utc, info.Value.DeletedUtc.Kind);
        }

        [Fact]
        public void ParseInfo_Version1_FixedLengthPath()
        {
            DateTime when = new(2015, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            var data = new byte[24 + 520];
            BitConverter.GetBytes(1L).CopyTo(data, 0);
            BitConverter.GetBytes(123L).CopyTo(data, 8);
            BitConverter.GetBytes(when.ToFileTimeUtc()).CopyTo(data, 16);
            Encoding.Unicode.GetBytes(@"D:\alt\x.doc").CopyTo(data, 24);
            var info = WinRecycleBin.ParseInfo(data);
            Assert.Equal(@"D:\alt\x.doc", info?.Path);
            Assert.Equal(when, info?.DeletedUtc);
        }

        [Fact]
        public void ParseInfo_Broken_IsNull()
        {
            byte[] ok = InfoV2(@"C:\a.txt", DateTime.UtcNow);
            Assert.Null(WinRecycleBin.ParseInfo(Array.Empty<byte>()));
            Assert.Null(WinRecycleBin.ParseInfo(ok.AsSpan(0, 20).ToArray()));          // zu kurz
            Assert.Null(WinRecycleBin.ParseInfo(ok.AsSpan(0, ok.Length - 4).ToArray())); // Pfad abgeschnitten
            byte[] unknown = (byte[])ok.Clone();
            BitConverter.GetBytes(7L).CopyTo(unknown, 0);                                // unbekannte Fassung
            Assert.Null(WinRecycleBin.ParseInfo(unknown));
            byte[] negative = (byte[])ok.Clone();
            BitConverter.GetBytes(-1).CopyTo(negative, 24);                              // Länge negativ
            Assert.Null(WinRecycleBin.ParseInfo(negative));
            byte[] badTime = (byte[])ok.Clone();
            BitConverter.GetBytes(-5L).CopyTo(badTime, 16);                              // Zeit ungültig
            Assert.Null(WinRecycleBin.ParseInfo(badTime));
            byte[] empty = InfoV2("", DateTime.UtcNow);                                  // kein Pfad
            Assert.Null(WinRecycleBin.ParseInfo(empty));
        }

        /// <summary>$I-Datei wie ab Windows 10: Fassung 2, Größe, Löschzeit, Länge des Pfads in Zeichen samt Endnull, Pfad.</summary>
        static byte[] InfoV2(string path, DateTime deletedUtc)
        {
            byte[] p = Encoding.Unicode.GetBytes(path + "\0");
            var data = new byte[28 + p.Length];
            BitConverter.GetBytes(2L).CopyTo(data, 0);
            BitConverter.GetBytes(42L).CopyTo(data, 8);
            BitConverter.GetBytes(deletedUtc.ToFileTimeUtc()).CopyTo(data, 16);
            BitConverter.GetBytes(path.Length + 1).CopyTo(data, 24);
            p.CopyTo(data, 28);
            return data;
        }

        /// <summary>Holt alles mit diesem Originalpfad aus dem Papierkorb zurück und löscht es endgültig (Aufräumen nach dem Test).</summary>
        void Purge(string path)
        {
            for (int i = 0; i < 20; i++)
            {
                DeleteHere(path);
                if (shell.RestoreFromRecycleBin(path, DateTime.MinValue) != null) break;
            }
            DeleteHere(path);
        }

        static void DeleteHere(string path)
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else if (File.Exists(path)) File.Delete(path);
        }
    }
}
