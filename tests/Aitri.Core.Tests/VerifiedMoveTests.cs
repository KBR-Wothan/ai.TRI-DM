using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Sicheres Verschieben (<see cref="VerifiedMove"/>, Konzept 5.3): auf demselben Laufwerk ein Umbenennen ohne Ersetzen; über Laufwerke
    /// in eine eigene Teildatei kopieren, prüfen, umbenennen, erst dann die Quelle löschen – am echten Dateisystem (Temp-Ordner), „anderes
    /// Laufwerk“ über <see cref="FaultyFileSystem.SameVolumeResult"/>. In der Sprach-Sammlung, weil Meldungen verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class VerifiedMoveTests : IDisposable
    {
        readonly TempTree _t = new("aitri-vmove-");
        readonly FaultyFileSystem _fs = new(TestPlatform.Windows().Fs);
        readonly Guid _id = Guid.NewGuid();

        public VerifiedMoveTests() => L.Init("de");

        public void Dispose() => _t.Dispose();

        static CancellationToken Ct => TestContext.Current.CancellationToken;

        [Fact]
        public async Task Move_SameVolume_NoReplace()
        {
            string from = _t.File("Transfer/Scan1.pdf", "neu");
            string taken = _t.File("Archiv/Beleg.pdf", "alt");

            // belegt: nichts ersetzt, beide bleiben, wie sie sind
            var e = await Assert.ThrowsAsync<FsException>(() => VerifiedMove.MoveAsync(_fs, from, taken, _id, Ct));
            Assert.Equal(FsError.AlreadyExists, e.Error);
            Assert.Equal("neu", File.ReadAllText(from));
            Assert.Equal("alt", File.ReadAllText(taken));

            string free = _t.P("Archiv/Beleg (2).pdf");
            await VerifiedMove.MoveAsync(_fs, from, free, _id, Ct);

            Assert.False(File.Exists(from));
            Assert.Equal("neu", File.ReadAllText(free));
            Assert.All(_fs.Renames, r => Assert.False(r.Replace));
            Assert.Equal(0, _fs.Calls(nameof(IFileSystem.Create)));                      // umbenannt, nicht kopiert
        }

        [Fact]
        public async Task Move_CrossVolume_Verified_TimesKept_SourceGone()
        {
            _fs.SameVolumeResult = false;
            byte[] data = TempTree.Random(300_000, 7);
            DateTime mtime = new(2026, 11, 3, 8, 15, 0, DateTimeKind.Utc);
            string from = _t.File("Transfer/Scan1.pdf", data, mtime);
            _t.Dir("Archiv");
            string to = _t.P("Archiv/Beleg.pdf");

            await VerifiedMove.MoveAsync(_fs, from, to, _id, Ct);

            Assert.False(File.Exists(from));
            Assert.Equal(data, File.ReadAllBytes(to));
            Assert.Equal(mtime, File.GetLastWriteTimeUtc(to));
            Assert.Empty(TempTree.PartFiles(_t.Root));
            Assert.All(_fs.Renames, r => Assert.False(r.Replace));
        }

        /// <summary>Review Focus 2: Abbruch mitten im Kopieren oder eine Kopie, die nicht übereinstimmt – die Teildatei ist weg, die Quelle bleibt.</summary>
        [Theory]
        [InlineData("abgebrochen")]
        [InlineData("Abweichung")]
        public async Task Move_CrossVolume_InterruptedOrMismatch_SourceIntact_PartRemoved(string what)
        {
            _fs.SameVolumeResult = false;
            byte[] data = TempTree.Random(3 * 1024 * 1024, 11);                                  // mehrere Schreibaufrufe
            string from = _t.File("Transfer/Scan1.pdf", data);
            _t.Dir("Archiv");
            string to = _t.P("Archiv/Beleg.pdf");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            if (what == "abgebrochen") _fs.OnWrite = n => { if (n == 2) cts.Cancel(); };
            else _fs.CorruptWriteNo = 2;

            Exception e = await Assert.ThrowsAnyAsync<Exception>(() => VerifiedMove.MoveAsync(_fs, from, to, _id, cts.Token));

            if (what == "abgebrochen") Assert.IsAssignableFrom<OperationCanceledException>(e);
            else Assert.Equal(L.T("Die Kopie stimmt nicht mit dem Original überein."), Assert.IsAssignableFrom<FsException>(e).Message);
            Assert.Equal(data, File.ReadAllBytes(from));
            Assert.False(File.Exists(to));
            Assert.Empty(TempTree.PartFiles(_t.Root));
            Assert.Empty(Directory.GetFiles(_t.P("Archiv"), "*", SearchOption.AllDirectories));
        }

        /// <summary>Eine fremde Teildatei unter dem Namen der eigenen (Rest eines Absturzes) wird nie überschrieben oder gelöscht.</summary>
        [Fact]
        public async Task Move_CrossVolume_ForeignPartUntouched()
        {
            _fs.SameVolumeResult = false;
            string from = _t.File("Transfer/Scan1.pdf", "beleg");
            string foreign = FileCopier.PartPath(_t.Dir("Archiv"), "Beleg.pdf", _id);
            File.WriteAllText(foreign, "einziges Exemplar");
            string to = _t.P("Archiv/Beleg.pdf");

            await VerifiedMove.MoveAsync(_fs, from, to, _id, Ct);

            Assert.Equal("beleg", File.ReadAllText(to));
            Assert.Equal("einziges Exemplar", File.ReadAllText(foreign));
            Assert.False(File.Exists(from));
        }

        /// <summary>
        /// Kopie geprüft und am Ziel, dann scheitert das Löschen der Quelle – auf SMB mitunter auch dann, wenn es gelang. Die Kopie wird nur
        /// entfernt, wenn die Quelle nachweislich noch da ist; lässt sich das nicht klären, bleiben beide (<see cref="BothCopiesKeptException"/>).
        /// </summary>
        [Theory]
        [InlineData("gelöscht, aber Fehler gemeldet")]
        [InlineData("Quelle schon weg")]
        [InlineData("Quelle bleibt")]
        [InlineData("Quelle nicht prüfbar")]
        public async Task Move_CrossVolume_SourceDeleteFails_OnlyCopyNeverDeleted(string outcome)
        {
            _fs.SameVolumeResult = false;
            string from = _t.File("Transfer/Scan1.pdf", "beleg");
            _t.Dir("Archiv");
            string to = _t.P("Archiv/Beleg.pdf");
            bool deleteHit = false, statFails = false;
            _fs.BeforeCall = (m, p) =>
            {
                if (!string.Equals(p, from, StringComparison.OrdinalIgnoreCase)) return;
                if (m == nameof(IFileSystem.Stat) && statFails)
                {
                    statFails = false;
                    throw new FsException(FsError.NetworkUnreachable, p, "Netzwerkpfad nicht erreichbar");
                }
                if (m != nameof(IFileSystem.DeleteFile) || deleteHit) return;
                deleteHit = true;
                switch (outcome)
                {
                    case "gelöscht, aber Fehler gemeldet":
                        File.Delete(from);
                        throw new FsException(FsError.NetworkUnreachable, p, "Netzwerkpfad nicht erreichbar");
                    case "Quelle schon weg":
                        File.Delete(from);
                        throw new FsException(FsError.NotFound, p, "Nicht (mehr) vorhanden");
                    case "Quelle bleibt":
                        throw new FsException(FsError.InUse, p, "Wird gerade von einem anderen Programm verwendet");
                    default:
                        statFails = true;
                        throw new FsException(FsError.NetworkUnreachable, p, "Netzwerkpfad nicht erreichbar");
                }
            };

            Exception? error = await Record.ExceptionAsync(() => VerifiedMove.MoveAsync(_fs, from, to, _id, Ct));

            Assert.True(deleteHit);
            Assert.Empty(TempTree.PartFiles(_t.Root));
            switch (outcome)
            {
                case "gelöscht, aber Fehler gemeldet":
                case "Quelle schon weg":
                    Assert.Null(error);                                                          // verschoben: die Kopie ist das einzige Exemplar
                    Assert.False(File.Exists(from));
                    Assert.Equal("beleg", File.ReadAllText(to));
                    break;
                case "Quelle bleibt":
                    Assert.Equal(FsError.InUse, Assert.IsAssignableFrom<FsException>(error).Error);
                    Assert.Equal("beleg", File.ReadAllText(from));                              // die eben angelegte Kopie ist wieder weg
                    Assert.False(File.Exists(to));
                    break;
                default:
                    var both = Assert.IsType<BothCopiesKeptException>(error);                    // lieber doppelt als verloren
                    Assert.Equal(to, both.Copy);
                    Assert.Contains(to, both.Message);
                    Assert.Equal("beleg", File.ReadAllText(from));
                    Assert.Equal("beleg", File.ReadAllText(to));
                    break;
            }
        }
    }
}
