using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static Aitri.Core.Tests.TestArchive;

namespace Aitri.Core.Tests
{
    /// <summary>Der Archivbestand (Konzept 5.7): Archivbaum einlesen, Namen zerlegen, schnell aktualisieren, nie auf dem UI-Thread.</summary>
    public class ArchiveIndexTests : IDisposable
    {
        readonly TempTree _t = new("aitri-archiv-");
        static readonly DateTime T1 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), T2 = T1.AddDays(1);

        public void Dispose() => _t.Dispose();

        static string P(string rel) => FsPath.Combine(Root, rel);
        static string Rel(params string[] segments) => Path.Combine(segments);

        static Task<ArchiveIndex> Run(RecordingFs fs, ArchiveIndex? previous = null, IProgress<int>? progress = null, CancellationToken ct = default, params string[] excluded)
            => ArchiveIndex.BuildAsync(fs, Root, excluded, Template, previous, progress, ct);

        [Fact]
        public async Task Index_Relative_ExcludedSkipped()
        {
            var fake = new FakeFileSystem();
            fake.AddDir(Root, D("Haus"), D("Privat"), D("Verknüpfung", link: true), F("Foto.jpg"), F("Notar Beispiel - Kaufvertrag - 240101.pdf"));
            fake.AddDir(P("Haus"), F("Schornsteinfeger Muster - RE 123-4567 - Gartenhaus - 240923.pdf"), D("Keller"));
            fake.AddDir(P(Rel("Haus", "Keller")), F("Notiz.txt"));
            fake.AddDir(P("Privat"), F("Geheim - x - 200101.pdf"), D("Tief"));
            fake.AddDir(P(Rel("Privat", "Tief")), F("Tief - y - 200102.pdf"));
            fake.AddDir(P("Verknüpfung"), F("Schleife - z - 200103.pdf"));
            var fs = new RecordingFs(fake);

            ArchiveIndex idx = await Run(fs, excluded: "privat");   // ohne Beachtung der Groß-/Kleinschreibung

            Assert.Equal(new[] { "Haus", Rel("Haus", "Keller") }, idx.Folders.OrderBy(x => x, StringComparer.Ordinal));
            Assert.Equal(4, idx.Files.Count);
            Assert.All(idx.Files, f => Assert.False(Path.IsPathRooted(f.Folder)));
            ArchiveFile schorn = Assert.Single(idx.Files, f => f.Name.StartsWith("Schornsteinfeger"));
            Assert.Equal(("Haus", "Schornsteinfeger Muster - RE 123-4567 - Gartenhaus - 240923", "Schornsteinfeger Muster", "RE 123-4567 - Gartenhaus", (DateOnly?)new DateOnly(2024, 9, 23)),
                (schorn.Folder, schorn.Name, schorn.Sender, schorn.Subject, schorn.Date));
            ArchiveFile foto = Assert.Single(idx.Files, f => f.Name == "Foto");
            Assert.Equal(("", (string?)null), (foto.Folder, foto.Sender));
            Assert.Equal(Root, idx.Root);
            // ausgeschlossene Teilbäume und Verknüpfungen wurden nicht einmal gelesen
            Assert.DoesNotContain(fs.Enumerated, d => d.Contains("Privat", StringComparison.OrdinalIgnoreCase) || d.Contains("Verknüpfung"));
        }

        [Fact]
        public async Task Index_Incremental_ReusesUnchangedLocalFolder()
        {
            string jobDir = _t.Dir("Jobs/Belege");
            var fake = new FakeFileSystem();
            fake.AddDir(Root, D("A1", T1), D("A2", T1));
            fake.AddDir(P("A1"), F("S1 - a - 240101.pdf"));
            fake.AddDir(P("A2"), F("S2 - b - 240102.pdf"));
            var fs = new RecordingFs(fake);
            fs.Mtimes[Root] = T1; fs.Mtimes[P("A1")] = T1; fs.Mtimes[P("A2")] = T1;

            ArchiveIndex first = await Run(fs);
            Assert.Equal(3, fs.Enumerated.Count);
            first.Save(jobDir);
            ArchiveIndex? loaded = ArchiveIndex.Load(jobDir);
            Assert.NotNull(loaded);

            // A2 bekommt eine Datei und eine neue Änderungszeit; Wurzel und A1 bleiben unverändert
            fake.AddDir(Root, D("A1", T1), D("A2", T2));
            fake.AddDir(P("A2"), F("S2 - b - 240102.pdf"), F("S2 - c - 240103.pdf"));
            fs.Mtimes[P("A2")] = T2;
            fs.Enumerated.Clear();

            ArchiveIndex second = await Run(fs, previous: loaded);

            Assert.Equal(new[] { P("A2") }, fs.Enumerated);
            Assert.Equal(3, second.Files.Count);
            Assert.Contains(second.Files, f => f.Folder == "A1" && f.Sender == "S1");
            Assert.Contains(second.Files, f => f.Folder == "A2" && f.Subject == "c");
            Assert.Equal(new[] { "A1", "A2" }, second.Folders.OrderBy(x => x, StringComparer.Ordinal));
        }

        [Fact]
        public async Task Index_Incremental_NewSubfolder_VanishedFolder()
        {
            var fake = new FakeFileSystem();
            fake.AddDir(Root, D("A1", T1), D("A2", T1));
            fake.AddDir(P("A1"), F("S1 - a - 240101.pdf"));
            fake.AddDir(P("A2"), F("S2 - b - 240102.pdf"));
            var fs = new RecordingFs(fake);
            fs.Mtimes[Root] = T1; fs.Mtimes[P("A1")] = T1; fs.Mtimes[P("A2")] = T1;
            ArchiveIndex first = await Run(fs);

            // A1 verschwindet (die Wurzel ändert sich), unter A2 entsteht ein Unterordner
            fake.AddDir(Root, D("A2", T2));
            fake.RemoveDir(P("A1"));
            fake.AddDir(P("A2"), F("S2 - b - 240102.pdf"), D("Neu", T2));
            fake.AddDir(P(Rel("A2", "Neu")), F("S3 - c - 240103.pdf"));
            fs.Mtimes[Root] = T2; fs.Mtimes[P("A2")] = T2; fs.Mtimes.Remove(P("A1"));

            ArchiveIndex second = await Run(fs, previous: first);

            Assert.Equal(new[] { "A2", Rel("A2", "Neu") }, second.Folders.OrderBy(x => x, StringComparer.Ordinal));
            Assert.DoesNotContain(second.Files, f => f.Sender == "S1");
            Assert.Contains(second.Files, f => f.Sender == "S3");
        }

        [Fact]
        public async Task Index_Incremental_OtherTemplateOrRoot_ReadsAll()
        {
            var fake = new FakeFileSystem();
            fake.AddDir(Root, D("A1", T1));
            fake.AddDir(P("A1"), F("S1_a_240101.pdf"));
            var fs = new RecordingFs(fake);
            fs.Mtimes[Root] = T1; fs.Mtimes[P("A1")] = T1;
            ArchiveIndex first = await Run(fs);
            fs.Enumerated.Clear();

            ArchiveIndex other = await ArchiveIndex.BuildAsync(fs, Root, [], "{Absender}_{Betreff}_{Datum:yyMMdd}", first, null, CancellationToken.None);

            Assert.Equal(2, fs.Enumerated.Count);
            Assert.Equal("S1", Assert.Single(other.Files).Sender);   // nach der neuen Vorlage zerlegt
        }

        [Fact]
        public async Task Index_Network_ReadsAll()
        {
            var fake = new FakeFileSystem();
            fake.AddDir(Root, D("A1", T1), D("A2", T1));
            fake.AddDir(P("A1"), F("S1 - a - 240101.pdf"));
            fake.AddDir(P("A2"), F("S2 - b - 240102.pdf"));
            var fs = new RecordingFs(fake) { Network = true };
            fs.Mtimes[Root] = T1; fs.Mtimes[P("A1")] = T1; fs.Mtimes[P("A2")] = T1;
            ArchiveIndex first = await Run(fs);
            fs.Enumerated.Clear();

            ArchiveIndex second = await Run(fs, previous: first);

            Assert.Equal(3, fs.Enumerated.Count);
            Assert.Equal(2, second.Files.Count);
        }

        [Fact]
        public async Task Index_Cancel()
        {
            var fake = new FakeFileSystem();
            fake.AddDir(Root, D("A1"), D("A2"));
            fake.AddDir(P("A1"), F("S1 - a - 240101.pdf"));
            fake.AddDir(P("A2"), F("S2 - b - 240102.pdf"));
            ManualResetEventSlim gate = fake.Block(P("A2"));
            var fs = new RecordingFs(fake);
            using var cts = new CancellationTokenSource();

            int callerThread = Environment.CurrentManagedThreadId;   // vor dem await: danach läuft der Test evtl. auf einem Pool-Thread
            Task<ArchiveIndex> task = Run(fs, ct: cts.Token);
            SpinWait.SpinUntil(() => { lock (fs.Enumerated) return fs.Enumerated.Contains(P("A2")); }, TimeSpan.FromSeconds(10));
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            // gelesen wurde nicht auf dem Thread des Aufrufers
            Assert.DoesNotContain(callerThread, fake.EnumerateThreads);
            gate.Set();
        }

        [Fact]
        public async Task Index_Cancelled_BeforeStart_NothingRead()
        {
            var fs = Fs([("A", "S - a - 240101.pdf", null)]);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(fs, ct: cts.Token));
            Assert.Empty(fs.Enumerated);
        }

        [Fact]
        public async Task Index_Progress_CountsFiles_Increasing()
        {
            var fs = Fs(Enumerable.Range(0, 5).Select(i => ("F" + (i % 2), "S - " + i + " - 240101.pdf", (DateTime?)null)));
            var progress = new SyncProgress();
            ArchiveIndex idx = await Run(fs, progress: progress);
            Assert.NotEmpty(progress.Values);
            Assert.Equal(idx.Files.Count, progress.Values[^1]);
            Assert.Equal(progress.Values.OrderBy(x => x), progress.Values);
        }

        [Fact]
        public async Task Index_UnreadableSubfolder_Skipped_RootError_Thrown()
        {
            var fake = new FakeFileSystem();
            fake.AddDir(Root, D("Gut"), D("Gesperrt"));
            fake.AddDir(P("Gut"), F("S - a - 240101.pdf"));
            fake.AddDir(P("Gesperrt"), F("S - b - 240102.pdf"));
            fake.Fail(P("Gesperrt"));
            ArchiveIndex idx = await Run(new RecordingFs(fake));
            Assert.Equal("Gut", Assert.Single(idx.Files).Folder);
            Assert.Equal(new[] { "Gesperrt" }, idx.Skipped);

            var broken = new FakeFileSystem();
            broken.AddDir(Root, F("x.pdf"));
            broken.Fail(Root);
            await Assert.ThrowsAsync<FsException>(() => Run(new RecordingFs(broken)));
        }


        [Fact]
        public async Task Index_HiddenSystemAndRecycleFolders_NotIndexed_UnreadableNotListed()
        {
            var fake = new FakeFileSystem();
            var hidden = D("Versteckt"); hidden.IsHidden = true;
            var system = D("Systemordner"); system.IsSystem = true;
            fake.AddDir(Root, D("Haus"), D("$RECYCLE.BIN"), D("System Volume Information"), D("#recycle"), D("@Recycle"), D(".Trash-1000"), hidden, system, D("Gesperrt"));
            fake.AddDir(P("Haus"), F("S - a - 240101.pdf"), D("$RECYCLE.BIN"));
            foreach (string n in new[] { "$RECYCLE.BIN", "System Volume Information", "#recycle", "@Recycle", ".Trash-1000", "Versteckt", "Systemordner" })
                fake.AddDir(P(n), F("Papierkorb - Rest - 200101.pdf"), D("Unter"));
            fake.AddDir(P(Rel("Haus", "$RECYCLE.BIN")), F("Papierkorb - Rest - 200101.pdf"));
            fake.AddDir(P("Gesperrt"));
            fake.Fail(P("Gesperrt"));
            var fs = new RecordingFs(fake);

            ArchiveIndex idx = await Run(fs);

            Assert.Equal(new[] { "Haus" }, idx.Folders);   // auch der unlesbare Ordner steht nicht darin
            Assert.Equal(new[] { "Gesperrt" }, idx.Skipped);
            Assert.Equal("S", Assert.Single(idx.Files).Sender);
            Assert.DoesNotContain(fs.Enumerated, d => d.Contains("RECYCLE", StringComparison.OrdinalIgnoreCase) || d.Contains("Volume") || d.Contains("Versteckt"));
            Assert.Equal(new[] { "Haus" }, ExampleSelector.FolderList(idx, []));
            Assert.All(ExampleSelector.Select(idx, [], new SenderList(), "Brief", 30), e => Assert.Equal("Haus", e.Folder));

            // auch beim schnellen Aktualisieren aus einem alten Stand
            fs.Mtimes[Root] = T1; fs.Mtimes[P("Haus")] = T1;
            ArchiveIndex again = await Run(fs, previous: idx);
            Assert.Equal(new[] { "Haus" }, again.Folders);
        }

        [Fact]
        public async Task Index_SaveLoad_RoundTrip_CorruptFile_Null()
        {
            string jobDir = _t.P("Jobs/Belege");
            Assert.Null(ArchiveIndex.Load(jobDir));
            ArchiveIndex idx = Build([("Haus", "Notar Beispiel - Kaufvertrag - 2008.pdf", T1), ("Haus/Keller", "Foto.jpg", T2)], ["Leer"]);
            idx.Save(jobDir);

            ArchiveIndex back = ArchiveIndex.Load(jobDir)!;
            Assert.Equal((idx.Root, idx.BuiltUtc), (back.Root, back.BuiltUtc));
            Assert.Equal(idx.Folders.OrderBy(x => x), back.Folders.OrderBy(x => x));
            Assert.Equal(idx.Files.OrderBy(f => f.Name), back.Files.OrderBy(f => f.Name));
            Assert.Contains("Leer", back.Folders);
            Assert.Equal(DateTimeKind.Utc, back.BuiltUtc.Kind);

            File.WriteAllText(Path.Combine(jobDir, "Archiv.json"), "{ kaputt");
            Assert.Null(ArchiveIndex.Load(jobDir));
        }
    }
}
