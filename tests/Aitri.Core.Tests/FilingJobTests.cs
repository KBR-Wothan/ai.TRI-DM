using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Stand 5: das Ablegen des Belegeingangs (<see cref="FilingJob"/>) meldet seine Pfadänderungen (<see cref="Job.PathChanges"/>), damit
    /// ein offener Listen-Tab mit Belegen aus dem Transferordner dem neuen Ort folgt. Am echten Dateisystem (Temp-Ordner), Papierkorb als
    /// Ersatz. In der Sprach-Sammlung, weil Titel verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class FilingJobTests : IDisposable
    {
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        readonly FilerTests.Env _e = new();

        public void Dispose() => _e.Dispose();

        static string[] Paths(PanelTab t) => t.View.Visible.Select(t.PathOf).ToArray();

        static FileRow Row(TransferEntry e) => new(e, e.Proposal!.Name, e.Proposal.Folder, false, null);

        static async Task<FilingJob> Run(FilingJob job)
        {
            var queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
            queue.Enqueue(job);
            await job.Completion.WaitAsync(Timeout, Ct);
            return job;
        }

        /// <summary>Zwei Zeilen: a.pdf wird abgelegt (Transfer → Archiv), b.pdf liegt schon inhaltsgleich im Archiv (Eintrag weg, To = null).</summary>
        [Fact]
        public async Task FilingJob_PathChanges_FiledAndAlreadyInArchive()
        {
            TransferEntry a = _e.Receipt("a.pdf", "a.pdf", @"Haus\Strom");
            TransferEntry b = _e.Receipt("b.pdf", "b.pdf", @"Haus\Strom");
            File.Copy(b.File, _e.T.P("Archiv/Haus/Strom/b.pdf"));
            var job = new FilingJob(_e.Filer(), [Row(a), Row(b)], _e.Job.Name);
            Assert.Empty(job.PathChanges);

            await Run(job);

            Assert.True(job.Outcomes[1].AlreadyInArchive);
            Assert.Equal(
                new[] { new PathChange(a.File, _e.T.P("Archiv/Haus/Strom/a.pdf")), new PathChange(b.File, null) },
                job.PathChanges);
        }

        /// <summary>
        /// Ein Beleg, der abgelegt ist, dessen Vermerk aber nicht ganz gelang (erkannter Text gesperrt: „Abgelegt, aber nicht alles vermerkt“),
        /// steht trotz Hinweis in den Pfadänderungen – die Datei ist schon verschoben, ein Listen-Tab darf den alten Pfad nicht behalten.
        /// </summary>
        [Fact]
        public async Task FilingJob_PathChanges_FiledButBookkeepingFailed_StillListed()
        {
            TransferEntry a = _e.Receipt("a.pdf", "a.pdf", @"Haus\Strom");
            var job = new FilingJob(_e.Filer(), [Row(a)], _e.Job.Name);

            using (new FileStream(_e.TextOf(a), FileMode.Open, FileAccess.Read, FileShare.None))      // der Text lässt sich nicht löschen
                await Run(job);

            string filed = _e.T.P("Archiv/Haus/Strom/a.pdf");
            FileOutcome o = Assert.Single(job.Outcomes);
            Assert.Equal(filed, o.FinalPath);
            Assert.StartsWith("Abgelegt, aber nicht alles vermerkt", o.Problem);
            Assert.True(File.Exists(filed));
            Assert.Equal(new[] { new PathChange(a.File, filed) }, job.PathChanges);
        }

        /// <summary>Ein Listen-Tab mit einem Beleg aus dem Transferordner zeigt nach dem Ablegen den neuen Pfad.</summary>
        [Fact]
        public async Task FilingJob_ListTabFollows()
        {
            TransferEntry a = _e.Receipt("a.pdf", "a.pdf", @"Haus\Strom");
            var ws = new Workspace(_e.P, _e.Transfer);
            try
            {
                await ws.Left.Active.NavigateAsync(_e.Transfer);
                PanelTab tab = ws.Left.Active;
                await tab.ShowListAsync(new TestListSource("Belege", _e.Transfer, [TestListSource.Entry(_e.Transfer, "a.pdf")], ListKind.Flat));
                Assert.Equal(new[] { a.File }, Paths(tab));

                var changes = new OwnChanges();
                changes.Changed += ws.ApplyPathChanges;
                var queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100));
                queue.Changed += changes.ReportFinished;
                var job = new FilingJob(_e.Filer(), [Row(a)], _e.Job.Name);
                queue.Enqueue(job);
                await job.Completion.WaitAsync(Timeout, Ct);

                string filed = _e.T.P("Archiv/Haus/Strom/a.pdf");
                Assert.True(SpinWait.SpinUntil(() => Paths(tab).Contains(filed), Timeout));
                Assert.Equal(new[] { filed }, Paths(tab));
            }
            finally
            {
                foreach (PanelTab t in ws.Left.Tabs.Concat(ws.Right.Tabs)) t.Dispose();
            }
        }
    }
}
