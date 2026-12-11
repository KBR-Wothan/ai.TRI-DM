using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Gelernt.json: Freigaben und Korrekturen eines Jobs (Konzept 5.7), über Prozesse nur unter Sperre.</summary>
    public class LearnedStoreTests : IDisposable
    {
        readonly TempTree _t = new("aitri-learned-");
        public void Dispose() => _t.Dispose();
        string JobDir => _t.P("Jobs/Belege");

        internal static LearnedEntry Entry(string sha, string root = @"X:\Archiv", bool corrected = false, string sender = "Notar Beispiel", DateTime? time = null)
            => new(sha, root, "Notar - Vertrag - 240101.pdf", @"Recht", "Notar Beispiel - Kaufvertrag - 240101.pdf", @"Haus\Recht", sender, corrected,
                time ?? new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc));

        [Fact]
        public void Learned_Missing_Empty_NothingCreated()
        {
            Assert.Empty(new LearnedStore(JobDir).All());
            Assert.False(Directory.Exists(JobDir));
        }

        [Fact]
        public void Learned_AddReplaceRemove_RoundTrip()
        {
            var store = new LearnedStore(JobDir);
            store.Add(Entry("aa"));
            store.Add(Entry("bb", corrected: true));
            store.Add(Entry("AA", sender: "Neu"));   // dieselbe Datei noch einmal freigegeben: ersetzt (SHA ohne Groß/Klein)

            var all = new LearnedStore(JobDir).All();
            Assert.Equal(2, all.Count);
            Assert.Equal("Neu", all.Single(e => e.Sha == "AA").Sender);
            Assert.True(all.Single(e => e.Sha == "bb").Corrected);
            Assert.Equal(DateTimeKind.Utc, all[0].TimeUtc.Kind);

            store.Remove("BB");
            store.Remove("gibt-es-nicht");
            Assert.Equal(new[] { "AA" }, store.All().Select(e => e.Sha));
            Assert.Contains("\"Corrected\"", File.ReadAllText(Path.Combine(JobDir, "Gelernt.json")));
        }

        [Fact]
        public void Learned_TwoWriters_NoLostAdd()
        {
            var a = new LearnedStore(JobDir);
            var b = new LearnedStore(JobDir);
            Task.WaitAll(
                Task.Run(() => { for (int i = 0; i < 40; i++) a.Add(Entry("a" + i)); }),
                Task.Run(() => { for (int i = 0; i < 40; i++) b.Add(Entry("b" + i)); }));
            Assert.Equal(80, new LearnedStore(JobDir).All().Count);
        }

        [Fact]
        public void Learned_BrokenFile_KeptAside_ReadsAsEmpty()
        {
            Directory.CreateDirectory(JobDir);
            string path = Path.Combine(JobDir, "Gelernt.json");
            File.WriteAllText(path, "{ kaputt");
            var store = new LearnedStore(JobDir);
            Assert.Empty(store.All());
            store.Add(Entry("aa"));
            Assert.Single(store.All());
            Assert.Single(Directory.GetFiles(JobDir, "Gelernt.json.defekt-*"));
        }
    }
}
