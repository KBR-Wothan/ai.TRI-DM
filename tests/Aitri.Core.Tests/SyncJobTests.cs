using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Angleichen als Auftrag (Konzept 5.6, Task 13) am echten Dateisystem (Temp-Ordner): Vergleich über <see cref="FolderCompare"/>, Plan über
    /// <see cref="SyncPlanner"/>, Ausführung über <see cref="SyncJob"/>. Der Papierkorb ist ein Ersatz im Temp-Ordner
    /// (<see cref="UndoPlannerTests.FakeBin"/>). In der Sprach-Sammlung (Gründe sind übersetzte Texte).
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class SyncJobTests
    {
        public SyncJobTests() => L.Init("de");

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static readonly DateTime T0 = new(2026, 3, 2, 10, 0, 0, DateTimeKind.Utc);
        static CancellationToken Ct => TestContext.Current.CancellationToken;
        static readonly string Sep = FsPath.Separator.ToString();

        sealed class Env : IDisposable
        {
            public Env(bool recycle = true, Func<IFileSystem, IFileSystem>? wrapFs = null)
            {
                var win = TestPlatform.Windows();
                Recyclable = _ => recycle;
                J = new UndoJournal(T.P("einst"));
                Bin = new UndoPlannerTests.FakeBin(T.P("korb"));
                Shell = new StubShell(win.Shell)
                {
                    RecycleFunc = Bin.Recycle,
                    RestoreFunc = Bin.Restore,
                    CanRestoreFunc = Bin.CanRestore,
                    CanRecycleFunc = p => Recyclable(p),
                };
                P = new TestPlatform(wrapFs?.Invoke(win.Fs) ?? win.Fs, Shell);
                Left = T.Dir("links");
                Right = T.Dir("rechts");
            }

            /// <summary>Hat der Pfad einen Papierkorb? Lässt sich zwischen Vorschau und Lauf ändern.</summary>
            public Func<string, bool> Recyclable { get; set; }

            /// <summary>Antworten auf Fehlerfragen des Auftrags (Vorgabe: keine erwartet).</summary>
            public ScriptedPrompt Prompt { get; set; } = new();

            public TempTree T { get; } = new("aitri-sync-");
            public UndoJournal J { get; }
            public UndoPlannerTests.FakeBin Bin { get; }
            public StubShell Shell { get; }
            public IPlatform P { get; }
            public string Left { get; }
            public string Right { get; }

            public string L(string rel, string content, DateTime? t = null) => T.File("links/" + rel, content, t ?? T0);
            public string R(string rel, string content, DateTime? t = null) => T.File("rechts/" + rel, content, t ?? T0);
            public string LP(string rel) => T.P("links/" + rel);
            public string RP(string rel) => T.P("rechts/" + rel);

            public async Task<IReadOnlyList<CompareRow>> CompareAsync()
                => await FolderCompare.RunAsync(new FsCompareSide(P.Fs, Left), new FsCompareSide(P.Fs, Right),
                    new CompareOptions(Recursive: true, DetectMoved: true, Content: false, IgnoreHourOffset: false, Excludes: []), null, null, Ct);

            public async Task<SyncJob> SyncAsync(IReadOnlyList<SyncItem> items, CopyDefaults? options = null, IReadOnlyCollection<SyncItem>? permanent = null)
            {
                var job = new SyncJob(P, Left, Right, items, J, options ?? new CopyDefaults(), permanent);
                await Run(job, Prompt);
                return job;
            }

            public void Dispose() => T.Dispose();
        }

        static async Task<Job> Run(Job job, ScriptedPrompt? prompt = null)
        {
            var queue = new JobQueue(prompt ?? new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            return job;
        }

        static string Rel(params string[] parts) => string.Join(Sep, parts);

        static SyncItem Item(IReadOnlyList<SyncItem> items, string? left, string? right)
            => items.Single(i => i.Row.Left == left && i.Row.Right == right);

        /// <summary>Dateien (Inhalt, Änderungszeit, Attribute) und Ordner einer Seite, relativ zu ihr.</summary>
        static SortedDictionary<string, string> Snapshot(string root)
        {
            var map = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string d in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
                map[Path.GetRelativePath(root, d)] = "<Ordner>";
            foreach (string f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                map[Path.GetRelativePath(root, f)] = File.ReadAllText(f) + " | " + File.GetLastWriteTimeUtc(f).Ticks + " | " + File.GetAttributes(f);
            return map;
        }

        [Fact]
        public async Task SyncJob_OneUndoAction_UndoRestoresAll()
        {
            using var e = new Env();
            e.L("neu.txt", "nur links");                               // → kopieren
            e.L("ueber.txt", "neue Fassung", T0.AddHours(2));          // → überschreibt rechts
            e.R("ueber.txt", "alte Fassung");
            e.R("nurrechts.txt", "nur rechts");                        // ← kopieren
            e.R("weg.txt", "wird gelöscht");                           // rechts löschen
            e.L(Rel("Ablage", "x.txt"), "verschobener Inhalt");        // verschoben: rechts angleichen (Ordner „Ablage“ entsteht rechts)
            e.R("x-alt.txt", "verschobener Inhalt");
            e.L(Rel("Neu", "Unter", "tief.txt"), "ganz neu");          // ein ganzer Ordner nur links
            var before = (Snapshot(e.Left), Snapshot(e.Right));

            IReadOnlyList<CompareRow> rows = await e.CompareAsync();
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(rows, SyncTemplate.BothComplete);
            Assert.True(SyncPlanner.SetAction(Item(items, null, "weg.txt"), SyncAction.DeleteRight));
            Assert.True(SyncPlanner.SetAction(Item(items, Rel("Ablage", "x.txt"), "x-alt.txt"), SyncAction.MatchRight));
            SyncJob job = await e.SyncAsync(items);

            Assert.Equal(JobState.Done, job.State);
            Assert.Empty(job.Skipped);
            Assert.Equal("nur links", File.ReadAllText(e.RP("neu.txt")));
            Assert.Equal("neue Fassung", File.ReadAllText(e.RP("ueber.txt")));
            Assert.Equal("nur rechts", File.ReadAllText(e.LP("nurrechts.txt")));
            Assert.False(File.Exists(e.RP("weg.txt")));
            Assert.Equal("verschobener Inhalt", File.ReadAllText(e.RP(Rel("Ablage", "x.txt"))));
            Assert.False(File.Exists(e.RP("x-alt.txt")));
            Assert.Equal("ganz neu", File.ReadAllText(e.RP(Rel("Neu", "Unter", "tief.txt"))));
            Assert.Contains(e.RP("ueber.txt"), e.Bin.Items);   // das alte Ziel liegt im Papierkorb

            // genau eine Aktion im Journal
            var (act, undone) = Assert.Single(e.J.Recent());
            Assert.False(undone);
            Assert.Equal(job.UndoActionId, act.Id);
            Assert.Equal(L.F("Angleichen ({0})", 8), act.Title);   // 5 Zeilen + Ordner „Neu“, „Neu\\Unter“ und die Datei darin
            UndoCheck check = UndoPlanner.Check(e.P, act);
            Assert.True(check.CanUndo, string.Join(" | ", check.Problems));

            // der Strg+Z-Weg: ein UndoJob
            Job undo = await Run(new UndoJob(e.P, e.J, act));
            Assert.True(undo.State == JobState.Done, string.Join(" | ", undo.Issues.Select(i => i.Path + ": " + i.Message)));
            Assert.Equal(before.Item1, Snapshot(e.Left));
            Assert.Equal(before.Item2, Snapshot(e.Right));
        }

        [Fact]
        public async Task SyncJob_ChangedSinceCompare_Skipped_Reported()
        {
            using var e = new Env();
            e.L("a.txt", "a");
            e.L("b.txt", "b");
            e.L("c.txt", "neu", T0.AddHours(1));
            e.R("c.txt", "alt");
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(await e.CompareAsync(), SyncTemplate.BothComplete);
            e.L("a.txt", "inzwischen anders und länger");      // Quelle geändert
            e.R("c.txt", "rechts inzwischen bearbeitet", T0.AddHours(3));   // Ziel des Überschreibens geändert

            SyncJob job = await e.SyncAsync(items);
            Assert.Equal(JobState.DoneWithIssues, job.State);
            Assert.Equal(2, job.Skipped.Count);
            Assert.All(job.Skipped, s => Assert.Equal(L.T("Seit dem Vergleich geändert"), s.Result));
            Assert.Contains(job.Issues, i => i.Path == e.RP("a.txt") && i.Message == L.T("Seit dem Vergleich geändert"));
            Assert.False(File.Exists(e.RP("a.txt")));
            Assert.Equal("rechts inzwischen bearbeitet", File.ReadAllText(e.RP("c.txt")));
            Assert.Equal("b", File.ReadAllText(e.RP("b.txt")));   // die übrigen laufen weiter
            Assert.Empty(e.Bin.Items);
        }

        [Fact]
        public async Task Sync_RenameTargetExists_SkippedNotOverwritten()
        {
            using var e = new Env();
            e.L("neu.txt", "derselbe Inhalt");
            e.R("alt.txt", "derselbe Inhalt");
            e.L("sonst.txt", "s");
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(await e.CompareAsync(), SyncTemplate.BothComplete);
            SyncItem moved = Item(items, "neu.txt", "alt.txt");
            Assert.Equal(CompareState.Moved, moved.Row.State);
            Assert.True(SyncPlanner.SetAction(moved, SyncAction.MatchRight));
            e.R("neu.txt", "fremd, seit dem Vergleich entstanden");   // der Zielname ist inzwischen belegt

            SyncJob job = await e.SyncAsync(items);
            var (it, result) = Assert.Single(job.Skipped);
            Assert.Same(moved, it);
            Assert.Equal(L.T("Ziel ist inzwischen belegt – nichts überschrieben"), result);
            Assert.Equal("fremd, seit dem Vergleich entstanden", File.ReadAllText(e.RP("neu.txt")));
            Assert.Equal("derselbe Inhalt", File.ReadAllText(e.RP("alt.txt")));
            Assert.Equal("s", File.ReadAllText(e.RP("sonst.txt")));   // die übrigen laufen weiter
            Assert.Contains(job.Issues, i => i.Message == result);

            // auch beim Kopieren: ein Ziel, das inzwischen entstanden ist, wird nie ersetzt
            using var f = new Env();
            f.L("k.txt", "links");
            IReadOnlyList<SyncItem> copy = SyncPlanner.Plan(await f.CompareAsync(), SyncTemplate.BothComplete);
            f.R("k.txt", "rechts neu entstanden");
            SyncJob job2 = await f.SyncAsync(copy);
            Assert.Equal(L.T("Ziel ist inzwischen belegt – nichts überschrieben"), Assert.Single(job2.Skipped).Result);
            Assert.Equal("rechts neu entstanden", File.ReadAllText(f.RP("k.txt")));
        }

        [Fact]
        public async Task Sync_TargetFolderGone_Skipped()
        {
            using var e = new Env();
            e.L(Rel("Akten", "a.txt"), "a");
            e.R(Rel("Akten", "b.txt"), "b");
            e.L(Rel("Akten", "Unter", "c.txt"), "c");   // ein ganzer Unterordner nur links (wird mit angelegt – aber nicht ohne „Akten“)
            e.L("x.txt", "x");
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(await e.CompareAsync(), SyncTemplate.BothComplete);
            Directory.Delete(e.RP("Akten"), recursive: true);   // seit dem Vergleich gelöscht

            SyncJob job = await e.SyncAsync(items);
            Assert.False(Directory.Exists(e.RP("Akten")));                 // nicht wieder angelegt
            Assert.Equal("x", File.ReadAllText(e.RP("x.txt")));            // die übrigen laufen weiter
            var reasons = job.Skipped.ToDictionary(s => s.Item.Row.Left ?? s.Item.Row.Right!, s => s.Result);
            Assert.Equal(L.T("Zielordner fehlt (seit dem Vergleich gelöscht)"), reasons[Rel("Akten", "a.txt")]);
            Assert.Equal(L.T("Seit dem Vergleich geändert"), reasons[Rel("Akten", "b.txt")]);   // ← kopieren: die Quelle ist weg
            Assert.Equal(L.T("Zielordner fehlt (seit dem Vergleich gelöscht)"), reasons[Rel("Akten", "Unter")]);
            Assert.Equal(L.T("Ordner darüber übersprungen"), reasons[Rel("Akten", "Unter", "c.txt")]);
        }

        [Fact]
        public async Task SyncJob_FolderMatch_OneRename_ChildrenAfter()
        {
            using var e = new Env();
            for (int i = 1; i <= 9; i++)
            {
                e.L(Rel("Projekt-Neu", $"{i}.txt"), $"Inhalt {i}");
                e.R(Rel("Projekt-Alt", $"{i}.txt"), $"Inhalt {i}");
            }
            e.L(Rel("Projekt-Neu", "10.txt"), "neue zehn", T0.AddHours(1));
            e.R(Rel("Projekt-Alt", "10.txt"), "alte 10");
            IReadOnlyList<CompareRow> rows = await e.CompareAsync();
            CompareRow folder = Assert.Single(rows);
            Assert.Equal(CompareState.FolderMoved, folder.State);
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(rows, SyncTemplate.RightLikeLeft);
            Assert.Equal(SyncAction.MatchRight, items[0].Action);
            SyncItem ten = Assert.Single(items[0].Children);
            Assert.Equal(SyncAction.CopyToRight, ten.Action);

            SyncJob job = await e.SyncAsync(items);
            Assert.Empty(job.Skipped);
            Assert.False(Directory.Exists(e.RP("Projekt-Alt")));
            Assert.Equal("neue zehn", File.ReadAllText(e.RP(Rel("Projekt-Neu", "10.txt"))));
            Assert.Equal("Inhalt 3", File.ReadAllText(e.RP(Rel("Projekt-Neu", "3.txt"))));
            UndoAction act = Assert.Single(e.J.Recent()).Action;
            // ein Ordner als ein Schritt, danach die Kindzeile (altes Ziel in den Papierkorb, dann kopiert)
            Assert.Equal(new[] { UndoStepKind.Renamed, UndoStepKind.Recycled, UndoStepKind.Copied }, act.Steps.Select(s => s.Kind));
            Assert.Equal(e.RP("Projekt-Alt"), act.Steps[0].From);
            Assert.Equal(e.RP("Projekt-Neu"), act.Steps[0].To);
            Assert.Contains(job.PathChanges, c => c.From == e.RP("Projekt-Alt") && c.To == e.RP("Projekt-Neu"));

            Job undo = await Run(new UndoJob(e.P, e.J, act));
            Assert.Equal(JobState.Done, undo.State);
            Assert.Equal("alte 10", File.ReadAllText(e.RP(Rel("Projekt-Alt", "10.txt"))));
        }

        [Fact]
        public async Task SyncJob_KeepsTimesAndAttributes()
        {
            using var e = new Env();
            DateTime old = new(2019, 5, 6, 7, 8, 10, DateTimeKind.Utc);
            string src = e.L("alt.txt", "Inhalt", old);
            File.SetAttributes(src, FileAttributes.Hidden | FileAttributes.Archive);
            string folder = e.T.Dir(Path.Combine("links", "Ordner"));
            e.L(Rel("Ordner", "in.txt"), "i", old);
            Directory.SetLastWriteTimeUtc(folder, old);
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(await e.CompareAsync(), SyncTemplate.BothComplete);

            // Kopier-Einstellungen ohne Zeiten und Attribute: beim Angleichen trotzdem an (F26)
            SyncJob job = await e.SyncAsync(items, new CopyDefaults { KeepTimes = false, KeepAttributes = false, Verify = true });
            Assert.Equal(JobState.Done, job.State);
            string dst = e.RP("alt.txt");
            Assert.Equal(old, File.GetLastWriteTimeUtc(dst));
            Assert.True(File.GetAttributes(dst).HasFlag(FileAttributes.Hidden));
            Assert.Equal(old, File.GetLastWriteTimeUtc(e.RP(Rel("Ordner", "in.txt"))));
            Assert.Equal(old, Directory.GetLastWriteTimeUtc(e.RP("Ordner")));
        }

        [Fact]
        public async Task SyncJob_NoRecycle_OnlyAfterConfirm()
        {
            using var e = new Env(recycle: false);
            e.R("weg.txt", "w");
            e.L("ueber.txt", "neu", T0.AddHours(1));
            e.R("ueber.txt", "alt");
            e.L("neu.txt", "n");
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(await e.CompareAsync(), SyncTemplate.RightLikeLeft);
            Assert.Equal(SyncAction.DeleteRight, Item(items, null, "weg.txt").Action);
            SyncSummary s = SyncPlanner.Summarize(items, e.Left, e.Right, e.Shell.CanRecycle);
            Assert.True(s.AnyNotUndoable);
            Assert.Equal(3, s.NotUndoable);

            // ohne Bestätigung: nichts endgültig gelöscht oder überschrieben
            SyncJob first = await e.SyncAsync(items);
            Assert.True(File.Exists(e.RP("weg.txt")));
            Assert.Equal("alt", File.ReadAllText(e.RP("ueber.txt")));
            Assert.Equal(2, first.Skipped.Count);
            Assert.Equal("n", File.ReadAllText(e.RP("neu.txt")));   // Kopieren ohne Ersetzen geht
            Assert.Empty(e.Shell.RecycleCalls);
            Assert.Empty(e.J.Recent());                              // ohne Papierkorb nichts aufgezeichnet (S4-R13, F17)

            // mit Bestätigung: endgültig, ohne Schritt
            IReadOnlyList<SyncItem> again = SyncPlanner.Plan(await e.CompareAsync(), SyncTemplate.RightLikeLeft);
            SyncJob second = await e.SyncAsync(again, permanent: SyncPlanner.Summarize(again, e.Left, e.Right, e.Shell.CanRecycle).NotUndoableItems);
            Assert.Empty(second.Skipped);
            Assert.False(File.Exists(e.RP("weg.txt")));
            Assert.Equal("neu", File.ReadAllText(e.RP("ueber.txt")));
            Assert.Empty(e.Shell.RecycleCalls);
            Assert.Empty(e.J.Recent());
            Assert.Contains(second.PathChanges, c => c.From == e.RP("weg.txt") && c.To == null);
        }

        /// <summary>
        /// Review I1: endgültig nur, was die Vorschau als „endgültig“ gezeigt hat und der Nutzer bestätigt hat. Hat beim Lauf auch ein anderer
        /// Eintrag keinen Papierkorb (vorübergehender Fehler, längerer Pfad), wird er übersprungen und genannt – nie endgültig gelöscht oder
        /// überschrieben.
        /// </summary>
        [Fact]
        public async Task SyncJob_Permanent_OnlyForConfirmedItems()
        {
            using var e = new Env();
            e.R("a.txt", "a");
            e.R("b.txt", "b");
            e.L("c.txt", "neu", T0.AddHours(1));
            e.R("c.txt", "alt");
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(await e.CompareAsync(), SyncTemplate.RightLikeLeft);
            SyncItem a = Item(items, null, "a.txt"), b = Item(items, null, "b.txt"), c = Item(items, "c.txt", "c.txt");
            Assert.Equal((SyncAction.DeleteRight, SyncAction.DeleteRight, SyncAction.CopyToRight), (a.Action, b.Action, c.Action));
            e.Recyclable = p => !p.EndsWith("a.txt", StringComparison.OrdinalIgnoreCase);   // Vorschau: nur a ohne Papierkorb
            SyncSummary s = SyncPlanner.Summarize(items, e.Left, e.Right, e.Shell.CanRecycle);
            Assert.Same(a, Assert.Single(s.NotUndoableItems));

            e.Recyclable = _ => false;                                                       // beim Lauf: nirgends ein Papierkorb
            SyncJob job = await e.SyncAsync(items, permanent: s.NotUndoableItems);
            Assert.False(File.Exists(e.RP("a.txt")));                                        // bestätigt: endgültig
            Assert.Equal("b", File.ReadAllText(e.RP("b.txt")));                              // nicht bestätigt: bleibt
            Assert.Equal("alt", File.ReadAllText(e.RP("c.txt")));
            var reasons = job.Skipped.ToDictionary(x => x.Item.Row.Right!, x => x.Result);
            Assert.Equal(2, reasons.Count);
            Assert.Equal(L.T("Kein Papierkorb – endgültiges Löschen nicht bestätigt"), reasons["b.txt"]);
            Assert.Equal(L.T("Kein Papierkorb – endgültiges Überschreiben nicht bestätigt"), reasons["c.txt"]);
            Assert.Empty(e.Shell.RecycleCalls);
        }

        /// <summary>
        /// Final-Review Minor 2: die alte Fassung ist schon im Papierkorb, das Umbenennen der neuen scheitert – der Grund sagt das ehrlich (und
        /// dass Strg+Z sie zurückholt), nicht „nichts überschrieben“ bzw. „Nicht kopiert“. Rückgängig holt die alte Fassung tatsächlich zurück.
        /// </summary>
        [Fact]
        public async Task SyncJob_RecycleOverwrite_RenameFails_HonestReason()
        {
            FaultyFileSystem? faulty = null;
            using var e = new Env(wrapFs: fs => faulty = new FaultyFileSystem(fs));
            e.L("ueber.txt", "neu", T0.AddHours(1));
            e.R("ueber.txt", "alt");
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(await e.CompareAsync(), SyncTemplate.BothComplete);
            faulty!.FailAt(nameof(IFileSystem.Rename), faulty.Calls(nameof(IFileSystem.Rename)) + 1, FsError.AccessDenied, persistent: true);
            e.Prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);
            SyncJob job = await e.SyncAsync(items);

            Assert.False(File.Exists(e.RP("ueber.txt")));
            Assert.Contains(e.RP("ueber.txt"), e.Bin.Items);
            var skipped = Assert.Single(job.Skipped);
            Assert.Equal(L.T("Alte Fassung liegt im Papierkorb, die neue wurde nicht abgelegt – Strg+Z holt die alte zurück"), skipped.Result);
            Assert.Contains("Papierkorb", skipped.Result);

            UndoAction act = Assert.Single(e.J.Recent()).Action;
            Job undo = await Run(new UndoJob(e.P, e.J, act));
            Assert.Equal(JobState.Done, undo.State);
            Assert.Equal("alt", File.ReadAllText(e.RP("ueber.txt")));
        }

        /// <summary>
        /// Review M1: beim Überschreiben entsteht die neue Fassung zuerst vollständig (Teildatei); erst dann kommt das alte Ziel in den Papierkorb.
        /// Scheitert das Kopieren, bleibt das alte Ziel, wo es war – keine Lücke.
        /// </summary>
        [Fact]
        public async Task SyncJob_Overwrite_CopyFirst_NoGapOnFailure()
        {
            FaultyFileSystem? faulty = null;
            using var e = new Env(wrapFs: fs => faulty = new FaultyFileSystem(fs));
            e.L("ueber.txt", "neu", T0.AddHours(1));
            e.R("ueber.txt", "alt");
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(await e.CompareAsync(), SyncTemplate.BothComplete);
            Assert.Equal(SyncAction.CopyToRight, Assert.Single(items).Action);
            bool partSeen = false;
            e.Shell.RecycleFunc = paths =>
            {
                partSeen = Directory.GetFiles(e.Right, "*" + FileCopier.PartSuffix).Length == 1;
                return e.Bin.Recycle(paths);
            };

            // die Quelle lässt sich nicht lesen: übersprungen, das alte Ziel bleibt (nicht im Papierkorb)
            faulty!.FailAt(nameof(IFileSystem.OpenRead), faulty.Calls(nameof(IFileSystem.OpenRead)) + 1, FsError.AccessDenied, persistent: true);
            e.Prompt = new ScriptedPrompt().Error(ErrorAnswer.Skip);
            SyncJob failed = await e.SyncAsync(items);
            Assert.Single(failed.Skipped);
            Assert.Equal("alt", File.ReadAllText(e.RP("ueber.txt")));
            Assert.Empty(e.Shell.RecycleCalls);
            Assert.Empty(Directory.GetFiles(e.Right, "*" + FileCopier.PartSuffix));

            // gelingt es: die Teildatei war fertig, als das alte Ziel in den Papierkorb kam
            using var e2 = new Env();
            e2.L("ueber.txt", "neu", T0.AddHours(1));
            e2.R("ueber.txt", "alt");
            IReadOnlyList<SyncItem> items2 = SyncPlanner.Plan(await e2.CompareAsync(), SyncTemplate.BothComplete);
            e2.Shell.RecycleFunc = paths =>
            {
                partSeen = Directory.GetFiles(e2.Right, "*" + FileCopier.PartSuffix).Length == 1;
                return e2.Bin.Recycle(paths);
            };
            SyncJob done = await e2.SyncAsync(items2);
            Assert.Empty(done.Skipped);
            Assert.True(partSeen);
            Assert.Equal("neu", File.ReadAllText(e2.RP("ueber.txt")));
            Assert.Empty(Directory.GetFiles(e2.Right, "*" + FileCopier.PartSuffix));
            UndoAction act = Assert.Single(e2.J.Recent()).Action;
            Assert.Equal(new[] { UndoStepKind.Recycled, UndoStepKind.Copied }, act.Steps.Select(x => x.Kind));
            Job undo = await Run(new UndoJob(e2.P, e2.J, act));
            Assert.Equal(JobState.Done, undo.State);
            Assert.Equal("alt", File.ReadAllText(e2.RP("ueber.txt")));
        }

        /// <summary>Review M4: scheitert der Schritt eines Ordners mit einer Ausnahme, wird auch nichts in ihn kopiert.</summary>
        [Fact]
        public async Task SyncJob_FolderStepThrows_ChildrenNotCopied()
        {
            FaultyFileSystem? faulty = null;
            using var e = new Env(wrapFs: fs => faulty = new FaultyFileSystem(fs));
            e.L(Rel("Neu", "a.txt"), "a");
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(await e.CompareAsync(), SyncTemplate.BothComplete);
            SyncItem folder = Item(items, "Neu", null);
            Assert.Equal(SyncAction.CopyToRight, folder.Action);
            Assert.Equal(SyncAction.CopyToRight, Assert.Single(folder.Children).Action);
            string target = e.RP("Neu");
            bool thrown = false;
            faulty!.BeforeCall = (method, path) =>
            {
                if (thrown || method != nameof(IFileSystem.Stat) || !string.Equals(path, target, StringComparison.OrdinalIgnoreCase)) return;
                thrown = true;
                throw new FsException(FsError.AccessDenied, path, "Testfehler");
            };
            SyncJob job = await e.SyncAsync(items);
            Assert.True(thrown);
            Assert.False(Directory.Exists(target));
            var reasons = job.Skipped.ToDictionary(x => x.Item.Row.Left!, x => x.Result);
            Assert.Equal(L.T("Ordner darüber übersprungen"), reasons[Rel("Neu", "a.txt")]);
        }

        /// <summary>
        /// Review M6: Angleichen in einem angeglichenen Ordner (B → A, darin x → y) meldet die Pfadänderung vom ursprünglichen Pfad aus
        /// (B\x → A\y), damit ein Listen-Tab mit B\x dem Eintrag folgt.
        /// </summary>
        [Fact]
        public async Task SyncJob_MatchInsideMatchedFolder_PathChangeFromOriginal()
        {
            using var e = new Env();
            for (int i = 1; i <= 9; i++)
            {
                e.L(Rel("A", $"{i}.txt"), $"Inhalt {i}");
                e.R(Rel("B", $"{i}.txt"), $"Inhalt {i}");
            }
            e.L(Rel("A", "y.txt"), "derselbe Inhalt");
            e.R(Rel("B", "x.txt"), "derselbe Inhalt");
            IReadOnlyList<CompareRow> rows = await e.CompareAsync();
            CompareRow folder = Assert.Single(rows);
            Assert.Equal(CompareState.FolderMoved, folder.State);
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(rows, SyncTemplate.RightLikeLeft);
            SyncItem child = Assert.Single(items[0].Children);
            Assert.Equal((SyncAction.MatchRight, SyncAction.MatchRight), (items[0].Action, child.Action));

            SyncJob job = await e.SyncAsync(items);
            Assert.Empty(job.Skipped);
            Assert.True(File.Exists(e.RP(Rel("A", "y.txt"))));
            Assert.Contains(job.PathChanges, c => c.From == e.RP("B") && c.To == e.RP("A"));
            Assert.Contains(job.PathChanges, c => c.From == e.RP(Rel("B", "x.txt")) && c.To == e.RP(Rel("A", "y.txt")));
            Assert.DoesNotContain(job.PathChanges, c => c.From == e.RP(Rel("A", "x.txt")));
        }

        [Fact]
        public async Task Refresh_AfterSync_ClassifiesAndNamesSkipped()
        {
            using var e = new Env();
            e.L("a.txt", "a");
            e.L("neu.txt", "derselbe Inhalt");
            e.R("alt.txt", "derselbe Inhalt");
            e.L("k.txt", "links");
            e.R("weg.txt", "w");
            IReadOnlyList<CompareRow> rows = await e.CompareAsync();
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(rows, SyncTemplate.RightLikeLeft);
            e.R("k.txt", "rechts inzwischen entstanden");
            SyncJob job = await e.SyncAsync(items);

            var replaced = new Dictionary<CompareRow, CompareRow?>(ReferenceEqualityComparer.Instance);
            var o = new CompareOptions(true, true, false, false, []);
            IReadOnlyList<CompareRow> fresh = SyncRefresh.Rebuild(rows, items, job, new FsCompareSide(e.P.Fs, e.Left), new FsCompareSide(e.P.Fs, e.Right), o, replaced);
            CompareRow a = Assert.Single(fresh, r => r.Left == "a.txt");
            Assert.Equal(CompareState.Equal, a.State);
            Assert.Equal("a.txt", a.Right);
            CompareRow moved = Assert.Single(fresh, r => r.Left == "neu.txt");
            Assert.Equal((CompareState.Equal, "neu.txt"), (moved.State, moved.Right));
            CompareRow k = Assert.Single(fresh, r => r.Left == "k.txt");
            Assert.Equal(L.F("Übersprungen: {0}", L.T("Ziel ist inzwischen belegt – nichts überschrieben")), k.Note);
            Assert.DoesNotContain(fresh, r => r.Right == "weg.txt");   // gelöscht: auf keiner Seite mehr etwas
            Assert.Equal(4, replaced.Count);
        }
    }
}
