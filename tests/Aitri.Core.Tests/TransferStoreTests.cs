using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Listen eines Belegeingang-Jobs im Job-Ordner: Transfer.json (Einträge der Vorschlagsliste), Verarbeitet.json (Duplikatschutz),
    /// Versuche.json (Fehlversuche der Texterkennung) – über Prozesse nur unter Sperre, neu gelesen, atomar ersetzt.
    /// </summary>
    public class TransferStoreTests : IDisposable
    {
        readonly TempTree _t = new("aitri-transfer-");

        public void Dispose() => _t.Dispose();

        string JobDir => _t.P("Jobs/Belege");

        static TransferEntry Entry(string file, string sha = "ab") => new() { File = file, Sha = sha, OriginalName = Path.GetFileName(file), AddedUtc = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc) };

        // ---------- Transfer.json ----------

        [Fact]
        public void Read_Missing_Empty_NothingCreated()
        {
            Assert.Empty(new TransferStore(JobDir).Read());
            Assert.False(Directory.Exists(JobDir));
        }

        [Fact]
        public void Update_RoundTrip_AllFields_EnumsAsText()
        {
            var store = new TransferStore(JobDir);
            store.Update(list => list.Add(new TransferEntry
            {
                File = @"C:\Scan\Transfer\Scan1.pdf",
                Sha = "aa11",
                SourceSha = "bb22",
                OriginalName = "Scan1.pdf",
                State = TransferState.Proposed,
                AddedUtc = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc),
                Marks = Marks.NewSender | Marks.EInvoice,
                Note = "Notiz",
                SettingsVersion = "0123456789abcdef",
                FiledPath = null,
                Proposal = new Proposal
                {
                    Name = "Stadtwerke - Abrechnung - 261204.pdf", Folder = @"Haus\Energie", KiName = "k", KiFolder = "kf", Reason = "Briefkopf",
                    NewSenderLong = "Stadtwerke Musterstadt GmbH", NewSenderShort = "Stadtwerke", Problem = null, Safe = true, NewFolder = true,
                },
            }));

            TransferEntry e = Assert.Single(new TransferStore(JobDir).Read());
            Assert.Equal((@"C:\Scan\Transfer\Scan1.pdf", "aa11", "bb22", "Scan1.pdf", TransferState.Proposed, Marks.NewSender | Marks.EInvoice, "Notiz", "0123456789abcdef"),
                (e.File, e.Sha, e.SourceSha, e.OriginalName, e.State, e.Marks, e.Note, e.SettingsVersion));
            Assert.Equal(new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc), e.AddedUtc);
            Assert.Equal(DateTimeKind.Utc, e.AddedUtc.Kind);
            Assert.Null(e.FiledPath);
            Proposal p = Assert.IsType<Proposal>(e.Proposal);
            Assert.Equal(("Stadtwerke - Abrechnung - 261204.pdf", @"Haus\Energie", "k", "kf", "Briefkopf", "Stadtwerke Musterstadt GmbH", "Stadtwerke", true, true),
                (p.Name, p.Folder, p.KiName, p.KiFolder, p.Reason, p.NewSenderLong, p.NewSenderShort, p.Safe, p.NewFolder));

            string json = File.ReadAllText(Path.Combine(JobDir, TransferStore.FileName));
            Assert.Contains("\"Proposed\"", json);
            Assert.Contains("NewSender", json);
            Assert.Contains("EInvoice", json);
            Assert.Empty(Directory.GetFiles(JobDir, "*.tmp"));
        }

        [Fact]
        public void Broken_KeptAside_ReadEmpty_UpdateStartsFresh()
        {
            Directory.CreateDirectory(JobDir);
            string path = Path.Combine(JobDir, TransferStore.FileName);
            File.WriteAllText(path, "{ kaputt");
            var store = new TransferStore(JobDir);

            Assert.Empty(store.Read());
            store.Update(list => list.Add(Entry("a.pdf")));

            Assert.Single(store.Read());
            string kept = Assert.Single(Directory.GetFiles(JobDir, TransferStore.FileName + ".defekt-*"));
            Assert.Equal("{ kaputt", File.ReadAllText(kept));   // nie still überschrieben
        }

        [Fact]
        public void Update_NullFieldsFromHandEdit_Normalized()
        {
            Directory.CreateDirectory(JobDir);
            File.WriteAllText(Path.Combine(JobDir, TransferStore.FileName), "[ { \"File\": \"a.pdf\", \"Sha\": null, \"OriginalName\": null }, null ]");

            TransferEntry e = Assert.Single(new TransferStore(JobDir).Read());
            Assert.Equal(("a.pdf", "", "", ""), (e.File, e.Sha, e.OriginalName, e.SourceSha));
        }

        [Fact]
        public async Task TransferStore_TwoWritersParallel_NoLostEntries()
        {
            // zwei Prozesse (zwei Instanzen) ändern je 200-mal: jeder fügt hinzu und ändert eigene Einträge – nichts geht verloren
            const int N = 200;
            var ct = TestContext.Current.CancellationToken;
            Task Writer(string prefix) => Task.Run(() =>
            {
                var store = new TransferStore(JobDir);
                for (int i = 0; i < N; i++)
                {
                    string file = prefix + i + ".pdf";
                    if (i % 2 == 0) store.Update(list => list.Add(Entry(file)));
                    else
                    {
                        // ändern: den eben hinzugefügten Eintrag auf „Proposed“ setzen und einen neuen hinzufügen
                        store.Update(list =>
                        {
                            list.Single(x => x.File == prefix + (i - 1) + ".pdf").State = TransferState.Proposed;
                            list.Add(Entry(file));
                        });
                    }
                }
            }, ct);

            await Task.WhenAll(Writer("A"), Writer("B"));

            IReadOnlyList<TransferEntry> all = new TransferStore(JobDir).Read();
            Assert.Equal(2 * N, all.Count);
            Assert.Equal(2 * N, all.Select(e => e.File).Distinct().Count());
            Assert.Equal(N, all.Count(e => e.State == TransferState.Proposed));
            Assert.Empty(Directory.GetFiles(JobDir, "*.tmp"));
            Assert.Empty(Directory.GetFiles(JobDir, "*.defekt-*"));
        }

        // ---------- Verarbeitet.json ----------

        [Fact]
        public void Processed_FindUpsertRemove()
        {
            var list = new ProcessedList(JobDir);
            Assert.Null(list.Find("ab"));
            Assert.False(Directory.Exists(JobDir));

            var t = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
            list.Upsert(new ProcessedRecord("ab", t, "Scan1.pdf", "Scan1.pdf", null, false));
            list.Upsert(new ProcessedRecord("cd", t, "Scan2.pdf", "Scan2 (2).pdf", null, true));
            // gleiche SHA (auch anders geschrieben): ersetzt
            list.Upsert(new ProcessedRecord("AB", t, "Scan1.pdf", "Scan1.pdf", @"C:\Archiv\x.pdf", true));

            var again = new ProcessedList(JobDir);
            Assert.Equal(new ProcessedRecord("AB", t, "Scan1.pdf", "Scan1.pdf", @"C:\Archiv\x.pdf", true), again.Find("ab"));
            Assert.Equal("Scan2 (2).pdf", again.Find("CD")!.TransferName);
            Assert.Equal(2, again.All().Count);

            again.Remove("ab");
            Assert.Null(list.Find("ab"));
            Assert.NotNull(list.Find("cd"));
        }

        [Fact]
        public async Task Processed_TwoWritersParallel_NoLostRecords()
        {
            const int N = 100;
            var ct = TestContext.Current.CancellationToken;
            var t = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
            Task Writer(string prefix) => Task.Run(() =>
            {
                var list = new ProcessedList(JobDir);
                for (int i = 0; i < N; i++)
                {
                    list.Upsert(new ProcessedRecord(prefix + i, t, "s.pdf", "s.pdf", null, false));
                    list.Upsert(new ProcessedRecord(prefix + i, t, "s.pdf", "s.pdf", null, true));
                }
            }, ct);

            await Task.WhenAll(Writer("a"), Writer("b"));

            IReadOnlyList<ProcessedRecord> all = new ProcessedList(JobDir).All();
            Assert.Equal(2 * N, all.Count);
            Assert.All(all, r => Assert.True(r.OriginalMoved));
        }

        // ---------- Versuche.json ----------

        [Fact]
        public void Attempts_CountAddRemove()
        {
            var a = new OcrAttempts(JobDir);
            Assert.Equal(0, a.Count("ab"));
            a.Remove("ab");
            Assert.False(Directory.Exists(JobDir));   // nichts angelegt, wo es nichts zu vermerken gibt

            Assert.Equal(1, a.Add("ab"));
            Assert.Equal(2, new OcrAttempts(JobDir).Add("AB"));
            Assert.Equal(1, a.Add("cd"));
            Assert.Equal(2, a.Count("ab"));

            a.Remove("ab");
            Assert.Equal(0, a.Count("ab"));
            Assert.Equal(1, a.Count("cd"));
        }
    }
}
