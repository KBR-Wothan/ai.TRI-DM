using System;
using System.Collections.Concurrent;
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
    /// Dateibefehle am echten Dateisystem (Temp-Ordner) mit <see cref="FakeUiHost"/>. Der Papierkorb ist durch <see cref="StubShell"/>
    /// ersetzt (löscht im Test einfach), damit nichts im echten Papierkorb landet. In der Sprach-Sammlung wegen Meldungsvergleichen.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    [SupportedOSPlatform("windows")]
    public class FileCommandsTests
    {
        public FileCommandsTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        sealed class Env : IDisposable
        {
            public required TempTree T;
            public required Workspace Ws;
            public required CommandRegistry R;
            public required CommandContext C;
            public required FakeUiHost Ui;
            public required AppServices S;
            public required StubShell Shell;
            public required FaultyFileSystem Fs;
            public PanelTab Left => Ws.Left.Active;
            public PanelTab Right => Ws.Right.Active;
            public JobQueue Queue => S.Queue!;
            public Task<bool> Run(string id) => R.ExecuteAsync(id, C);

            public void Select(params string[] names)
            {
                foreach (string n in names)
                {
                    Assert.True(Left.View.TrySelect(n), n);
                    Left.View.ToggleMark();
                }
            }

            public async Task<Job[]> AllJobsDone()
            {
                var jobs = Queue.Jobs.ToArray();
                foreach (var j in jobs) await j.Completion.WaitAsync(Timeout, Ct);
                return jobs;
            }

            public void Dispose()
            {
                foreach (var tab in Ws.Left.Tabs.Concat(Ws.Right.Tabs)) tab.Dispose();
                T.Dispose();
            }
        }

        /// <summary>Links L (a.txt 3 Byte, b.txt 2 Byte, Ordner sub mit s.txt 1 Byte), rechts R (leer); beide geladen, links aktiv.</summary>
        static async Task<Env> Setup()
        {
            var t = new TempTree("aitri-cmd-");
            t.File("L/a.txt", "aaa");
            t.File("L/b.txt", "bb");
            t.File("L/sub/s.txt", "s");
            t.Dir("R");
            var win = TestPlatform.Windows();
            var fs = new FaultyFileSystem(win.Fs);
            // Ersatz-Papierkorb: löscht im Test, damit nichts im echten Papierkorb landet
            var shell = new StubShell(win.Shell)
            {
                RecycleFunc = ps =>
                {
                    foreach (string p in ps)
                    {
                        if (File.Exists(p)) File.Delete(p);
                        else if (Directory.Exists(p)) Directory.Delete(p, recursive: true);
                    }
                    return Array.Empty<RecycleFailure>();
                },
            };
            var p = new TestPlatform(fs, shell);
            var ws = new Workspace(p, t.P("L"));
            await ws.Left.Active.NavigateAsync(t.P("L"));
            await ws.Right.Active.NavigateAsync(t.P("R"));
            var ui = new FakeUiHost();
            var s = new AppServices
            {
                Visits = new VisitStore(),
                Favorites = new Favorites(),
                Keys = KeyMap.FromTemplate("commander"),
                Queue = new JobQueue(new ScriptedPrompt(), TimeSpan.FromMilliseconds(100)),
            };
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            return new Env { T = t, Ws = ws, R = r, Ui = ui, S = s, Shell = shell, Fs = fs, C = new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = s } };
        }

        // ---------- Anlegen ----------

        [Fact]
        public async Task FileCommands_Mkdir_CursorOnNewFolder()
        {
            using var e = await Setup();
            e.Ui.NameResult = "Neuer Ordner X";

            Assert.True(await e.Run("file.mkdir"));

            Assert.True(Directory.Exists(e.T.P("L/Neuer Ordner X")));
            Assert.Equal("Neuer Ordner X", e.Left.View.Current!.Entry.Name);
            Assert.True(e.Left.View.Current.Entry.IsDir);
            Assert.Equal((L.T("Neuer Ordner"), ""), Assert.Single(e.Ui.NameAsks));
            // die Prüfung im Dialog ist die des Dateisystems (reine Textprüfung)
            Assert.Equal(e.C.Platform.Fs.ValidateName("a:b"), e.Ui.NameValidator!("a:b"));
            Assert.Null(e.Ui.NameValidator("gut"));
            Assert.Empty(e.Ui.Notes);
        }

        [Fact]
        public async Task FileCommands_NewFile_CursorOnEmptyFile()
        {
            using var e = await Setup();
            e.Ui.NameResult = "notiz.txt";

            Assert.True(await e.Run("file.newFile"));

            Assert.Equal(0, new FileInfo(e.T.P("L/notiz.txt")).Length);
            Assert.Equal("notiz.txt", e.Left.View.Current!.Entry.Name);
            Assert.Equal((L.T("Neue Datei"), ""), Assert.Single(e.Ui.NameAsks));
        }

        [Fact]
        public async Task FileCommands_Mkdir_ExistingName_Notifies_Cancel_DoesNothing()
        {
            using var e = await Setup();
            e.Ui.NameResult = "SUB";
            Assert.True(await e.Run("file.mkdir"));
            Assert.Equal((L.F("„{0}“ gibt es hier schon.", "SUB"), true), Assert.Single(e.Ui.Notes));

            e.Ui.NameResult = null;
            Assert.True(await e.Run("file.newFile"));
            Assert.Single(e.Ui.Notes);
            Assert.Equal(new[] { "a.txt", "b.txt", "sub" }, Directory.EnumerateFileSystemEntries(e.T.P("L")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        }

        /// <summary>Anlegen, Kopieren, Verschieben und Papierkorb zeichnen über das Journal der Dienste auf (je Befehl eine Aktion).</summary>
        [Fact]
        public async Task FileCommands_RecordUndo_InServicesJournal()
        {
            using var e = await Setup();
            var journal = new UndoJournal(e.T.P("einst"));
            e.S.Undo = journal;

            e.Ui.NameResult = "Neu";
            Assert.True(await e.Run("file.mkdir"));
            e.Ui.NameResult = "neu.txt";
            Assert.True(await e.Run("file.newFile"));
            Assert.True(e.Left.View.TrySelect("a.txt"));
            Assert.True(await e.Run("file.copy"));
            await e.AllJobsDone();
            Assert.True(e.Left.View.TrySelect("b.txt"));
            Assert.True(await e.Run("file.move"));
            await e.AllJobsDone();
            Assert.True(e.Left.View.TrySelect("sub"));
            Assert.True(await e.Run("file.delete"));
            await e.AllJobsDone();

            var recent = journal.Recent();
            Assert.Equal(new[] { UndoStepKind.Created, UndoStepKind.Created, UndoStepKind.Copied, UndoStepKind.Moved, UndoStepKind.Recycled },
                recent.Reverse().Select(x => Assert.Single(x.Action.Steps).Kind));
            Assert.All(recent, x => Assert.Equal(UndoRecorder.UserOrigin, x.Action.Origin));
            Assert.Empty(e.Ui.Notes);
        }

        // ---------- unvollständige Liste ----------

        /// <summary>Liefert den ersten Eintrag, nach einer Pause (der erste Block wird angezeigt) den zweiten, dann scheitert das Lesen.</summary>
        static IEnumerable<FileEntry> BreaksAfterTwo(string dir, IEnumerable<FileEntry> entries)
        {
            int n = 0;
            foreach (var entry in entries)
            {
                if (n == 1) Thread.Sleep(120);
                if (n == 2) throw new FsException(FsError.NetworkUnreachable, dir, "Netzwerk weg");
                n++;
                yield return entry;
            }
        }

        /// <summary>
        /// Das Lesen von M brach ab, nachdem schon Einträge angezeigt wurden: F5, F6, F8 und Umschalt+F8 fragen vor dem Auftrag nach
        /// (Standard: Abbrechen). Nein → kein Dialog, kein Auftrag; „Trotzdem“ → weiter wie sonst. Nach vollständigem Laden keine Frage mehr.
        /// </summary>
        [Fact]
        public async Task FileCommands_PartialList_AsksBeforeCopyMoveDelete()
        {
            using var e = await Setup();
            e.T.File("M/x1.txt", "1");
            e.T.File("M/x2.txt", "2");
            e.T.File("M/x3.txt", "3");
            string m = e.T.P("M");
            e.Fs.EnumerateHook = (dir, entries) => string.Equals(dir, m, StringComparison.OrdinalIgnoreCase) ? BreaksAfterTwo(dir, entries) : entries;
            await e.Left.NavigateAsync(m);
            Assert.Equal(m, e.Left.Path);
            Assert.Equal(LoadState.Failed, e.Left.State);
            Assert.True(e.Left.Partial);
            e.Select(e.Left.View.Visible.Where(i => !i.IsParent).Select(i => i.Entry.Name).ToArray());   // „alles“ markiert – aber nicht x3

            string question = L.T("Die Liste ist unvollständig – nicht alle Einträge dieses Ordners wurden gelesen. Trotzdem nur mit den angezeigten Einträgen fortfahren?");
            foreach (string id in new[] { "file.copy", "file.move", "file.delete", "file.deletePermanent" })
            {
                e.Ui.Confirms.Clear();
                Assert.True(await e.Run(id));
                var q = Assert.Single(e.Ui.Confirms);
                Assert.Equal(question, q.Message);
                Assert.False(q.YesIsDefault, id);
            }
            Assert.Equal(0, e.Ui.Count(nameof(IUiHost.AskCopyAsync)));
            Assert.Empty(e.Ui.DeleteConfirms);
            Assert.Empty(e.Queue.Jobs);

            // „Trotzdem“: Kopieren der angezeigten Einträge wie sonst
            e.Ui.ConfirmResult = true;
            Assert.True(await e.Run("file.copy"));
            Assert.Equal(1, e.Ui.Count(nameof(IUiHost.AskCopyAsync)));
            Assert.Equal(JobState.Done, Assert.Single(await e.AllJobsDone()).State);
            Assert.True(File.Exists(e.T.P("R/x1.txt")));

            // vollständig neu gelesen: keine Frage mehr
            e.Fs.EnumerateHook = null;
            await e.Left.NavigateAsync(m);
            Assert.False(e.Left.Partial);
            e.Ui.Confirms.Clear();
            e.Ui.ConfirmDeleteResult = false;
            Assert.True(e.Left.View.TrySelect("x3.txt"));
            Assert.True(await e.Run("file.delete"));
            Assert.Empty(e.Ui.Confirms);
            Assert.Single(e.Ui.DeleteConfirms);
        }

        // ---------- Löschen ----------

        [Fact]
        public async Task FileCommands_Delete_ConfirmFalse_NothingDeleted()
        {
            using var e = await Setup();
            e.Select("a.txt", "sub");
            e.Ui.ConfirmDeleteResult = false;

            Assert.True(await e.Run("file.delete"));

            var c = Assert.Single(e.Ui.DeleteConfirms);
            Assert.False(c.Permanent);
            Assert.False(c.NoRecycle);
            Assert.Equal((1, 1, 3L), (c.Summary.Files, c.Summary.Folders, c.Summary.Bytes));   // nur die gewählten Einträge, Ordner nicht durchgezählt
            Assert.Equal(new[] { "sub", "a.txt" }, c.Summary.Names);   // in Panelreihenfolge
            Assert.Empty(e.Queue.Jobs);
            Assert.Empty(e.Shell.RecycleCalls);
            Assert.True(File.Exists(e.T.P("L/a.txt")));
            Assert.True(File.Exists(e.T.P("L/sub/s.txt")));
        }

        [Fact]
        public async Task FileCommands_Delete_Confirmed_ToRecycleBin()
        {
            using var e = await Setup();
            e.Select("a.txt", "sub");

            Assert.True(await e.Run("file.delete"));

            Assert.Single(e.Ui.DeleteConfirms);
            var job = Assert.IsType<DeleteJob>(Assert.Single(await e.AllJobsDone()));
            Assert.False(job.Permanent);
            Assert.False(job.Parallel);
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal(new[] { e.T.P("L/sub"), e.T.P("L/a.txt") }, Assert.Single(e.Shell.RecycleCalls));   // Reihenfolge der Ansicht: Ordner zuerst
            Assert.False(File.Exists(e.T.P("L/a.txt")));
        }

        [Fact]
        public async Task FileCommands_Delete_ConfirmRecycleOff_NoQuestion()
        {
            using var e = await Setup();
            e.S.Settings.ConfirmRecycle = false;
            Assert.True(e.Left.View.TrySelect("b.txt"));

            Assert.True(await e.Run("file.delete"));

            Assert.Empty(e.Ui.DeleteConfirms);
            Assert.Single(await e.AllJobsDone());
            Assert.Equal(new[] { e.T.P("L/b.txt") }, Assert.Single(e.Shell.RecycleCalls));
        }

        [Fact]
        public async Task Delete_NoRecycleAvailable_AsksWithNoRecycleTrue()
        {
            using var e = await Setup();
            e.S.Settings.ConfirmRecycle = false;        // ohne Papierkorb wird trotzdem gefragt
            e.Shell.CanRecycleFunc = _ => false;
            e.Select("a.txt", "sub");

            e.Ui.ConfirmDeleteResult = false;
            Assert.True(await e.Run("file.delete"));
            var c = Assert.Single(e.Ui.DeleteConfirms);
            Assert.Equal(((2, 1, 4L), false, true), ((c.Summary.Files, c.Summary.Folders, c.Summary.Bytes), c.Permanent, c.NoRecycle));   // vollständig gezählt: a.txt, sub, sub\s.txt
            Assert.Equal(new[] { "sub", "a.txt" }, c.Summary.Names);   // in Panelreihenfolge   // genannt werden nur die gewählten Einträge
            Assert.Empty(e.Queue.Jobs);
            Assert.True(File.Exists(e.T.P("L/a.txt")));

            e.Ui.ConfirmDeleteResult = true;
            Assert.True(await e.Run("file.delete"));
            var job = Assert.IsType<DeleteJob>(Assert.Single(await e.AllJobsDone()));
            Assert.True(job.Permanent);
            Assert.Equal(JobState.Done, job.State);
            Assert.False(File.Exists(e.T.P("L/a.txt")));
            Assert.False(Directory.Exists(e.T.P("L/sub")));
            Assert.Empty(e.Shell.RecycleCalls);
        }

        [Fact]
        public async Task Delete_PartlyWithoutRecycleBin_RestGoesToBin()
        {
            using var e = await Setup();
            e.Shell.CanRecycleFunc = p => !p.EndsWith("sub", StringComparison.OrdinalIgnoreCase);
            e.Select("a.txt", "sub");

            Assert.True(await e.Run("file.delete"));

            // eine Rückfrage, sie zählt nur, was endgültig gelöscht würde
            var nb = Assert.Single(e.Ui.DeleteConfirms);
            Assert.Equal(((1, 1, 1L), false, true), ((nb.Summary.Files, nb.Summary.Folders, nb.Summary.Bytes), nb.Permanent, nb.NoRecycle));
            var jobs = (await e.AllJobsDone()).Cast<DeleteJob>().ToArray();
            Assert.Equal(2, jobs.Length);
            Assert.Equal(new[] { e.T.P("L/a.txt") }, jobs.Single(j => !j.Permanent).Paths);
            Assert.Equal(new[] { e.T.P("L/sub") }, jobs.Single(j => j.Permanent).Paths);
            Assert.Equal(new[] { e.T.P("L/a.txt") }, Assert.Single(e.Shell.RecycleCalls));
            Assert.False(Directory.Exists(e.T.P("L/sub")));
            Assert.True(File.Exists(e.T.P("L/b.txt")));
        }

        [Fact]
        public async Task FileCommands_DeletePermanent_AlwaysAsks_WithMeasuredSummary()
        {
            using var e = await Setup();
            e.S.Settings.ConfirmRecycle = false;
            e.Left.View.MarkAll();

            e.Ui.ConfirmDeleteResult = false;
            Assert.True(await e.Run("file.deletePermanent"));
            var pc = Assert.Single(e.Ui.DeleteConfirms);
            Assert.Equal(((3, 1, 6L), true, false), ((pc.Summary.Files, pc.Summary.Folders, pc.Summary.Bytes), pc.Permanent, pc.NoRecycle));
            Assert.Equal(3, pc.Summary.Names.Count);
            Assert.Empty(e.Queue.Jobs);
            Assert.True(File.Exists(e.T.P("L/a.txt")));

            e.Ui.ConfirmDeleteResult = true;
            Assert.True(await e.Run("file.deletePermanent"));
            var job = Assert.IsType<DeleteJob>(Assert.Single(await e.AllJobsDone()));
            Assert.True(job.Permanent);
            Assert.Empty(Directory.EnumerateFileSystemEntries(e.T.P("L")));
            Assert.Empty(e.Shell.RecycleCalls);
        }

        /// <summary>Dispatcher mit eigenem Thread als Synchronisationskontext: Fortsetzungen der Befehle laufen dort weiter wie in der Oberfläche.</summary>
        sealed class DispatcherContext(ThreadDispatcher d) : SynchronizationContext
        {
            public override void Post(SendOrPostCallback cb, object? state) => d.Post(() => cb(state));
        }

        [Fact]
        public async Task FileCommands_FileSystemNeverOnDispatcherThread()
        {
            using var e = await Setup();
            using var disp = new ThreadDispatcher();
            var touched = new ConcurrentBag<(string What, int Thread)>();
            e.Fs.BeforeCall = (m, _) => touched.Add((m, Environment.CurrentManagedThreadId));
            e.Shell.CanRecycleFunc = _ => { touched.Add(("CanRecycle", Environment.CurrentManagedThreadId)); return false; };
            var ctx = new DispatcherContext(disp);

            Task<bool> OnDispatcher(string id)
            {
                var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                disp.Post(() =>
                {
                    SynchronizationContext.SetSynchronizationContext(ctx);
                    e.Run(id).ContinueWith(t => { if (t.IsFaulted) done.SetException(t.Exception!); else done.SetResult(t.Result); }, TaskScheduler.Default);
                });
                return done.Task.WaitAsync(Timeout, Ct);
            }

            e.Ui.NameResult = "neu";
            Assert.True(await OnDispatcher("file.mkdir"));
            Assert.True(disp.Invoke(() => e.Left.View.Current!.Entry.Name) == "neu");
            Assert.True(disp.Invoke(() => e.Left.View.TrySelect("sub")));
            e.Ui.ConfirmDeleteResult = false;
            Assert.True(await OnDispatcher("file.deletePermanent"));
            Assert.True(await OnDispatcher("file.delete"));

            Assert.Contains(touched, x => x.What == nameof(IFileSystem.CreateDirectory));
            Assert.Contains(touched, x => x.What == nameof(IFileSystem.Enumerate));       // Zählen für die Rückfrage
            Assert.Contains(touched, x => x.What == "CanRecycle");
            Assert.DoesNotContain(touched, x => x.Thread == disp.ThreadId);
            Assert.Equal(2, e.Ui.DeleteConfirms.Count);
        }

        // ---------- Kopieren und Verschieben ----------

        [Fact]
        public async Task FileCommands_Copy_ProposalFromSelection_Enqueued()
        {
            using var e = await Setup();
            e.Select("a.txt", "b.txt");
            e.S.Settings.Copy.Verify = true;

            Assert.True(await e.Run("file.copy"));

            var p = Assert.Single(e.Ui.CopyProposals);
            Assert.Equal(new[] { e.T.P("L/a.txt"), e.T.P("L/b.txt") }, p.Sources);
            Assert.Equal(e.T.P("R"), p.TargetDir);
            Assert.True(p.Options.Verify);
            Assert.False(p.Move);
            Assert.False(p.StartNow);
            var job = Assert.IsType<CopyJob>(Assert.Single(await e.AllJobsDone()));
            Assert.False(job.Parallel);
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("aaa", File.ReadAllText(e.T.P("R/a.txt")));
            Assert.True(File.Exists(e.T.P("L/a.txt")));
        }

        [Fact]
        public async Task FileCommands_Move_StartNow_RunsParallel()
        {
            using var e = await Setup();
            Assert.True(e.Left.View.TrySelect("sub"));
            e.Ui.CopyAnswer = p => p with { StartNow = true };

            Assert.True(await e.Run("file.move"));

            Assert.True(Assert.Single(e.Ui.CopyProposals).Move);
            var job = Assert.IsType<MoveJob>(Assert.Single(await e.AllJobsDone()));
            Assert.True(job.Parallel);
            Assert.Equal(JobState.Done, job.State);
            Assert.Equal("s", File.ReadAllText(e.T.P("R/sub/s.txt")));
            Assert.False(Directory.Exists(e.T.P("L/sub")));
        }

        [Fact]
        public async Task FileCommands_Move_IntoItself_NotifiesError_NoJob()
        {
            using var e = await Setup();
            Assert.True(e.Left.View.TrySelect("sub"));
            e.Ui.CopyAnswer = p => p with { TargetDir = Path.Combine(p.Sources[0], "x") };

            Assert.True(await e.Run("file.move"));

            Assert.Equal((L.T("Ein Ordner kann nicht in sich selbst verschoben werden."), true), Assert.Single(e.Ui.Notes));
            Assert.Empty(e.Queue.Jobs);
        }

        [Fact]
        public async Task FileCommands_Copy_DialogCancelled_NoJob()
        {
            using var e = await Setup();
            Assert.True(e.Left.View.TrySelect("a.txt"));
            e.Ui.CopyAnswer = _ => null;

            Assert.True(await e.Run("file.copy"));

            Assert.Empty(e.Queue.Jobs);
            Assert.Empty(e.Ui.Notes);
        }

        [Fact]
        public async Task FileCommands_NotAvailable_WithoutQueueOrSelection()
        {
            using var e = await Setup();
            Assert.True(e.Left.View.TrySelect("a.txt"));
            foreach (string id in new[] { "file.copy", "file.move", "file.delete", "file.deletePermanent", "file.rename", "file.openDefault" })
                Assert.True(e.R.CanExecute(id, e.C), id);

            // ".." unter dem Cursor, nichts markiert
            e.Left.View.Cursor = 0;
            Assert.True(e.Left.View.Current!.IsParent);
            foreach (string id in new[] { "file.copy", "file.move", "file.delete", "file.deletePermanent", "file.rename", "file.openDefault" })
                Assert.False(e.R.CanExecute(id, e.C), id);
            Assert.True(e.R.CanExecute("file.mkdir", e.C));

            // ohne Warteschlange keine Aufträge
            Assert.True(e.Left.View.TrySelect("a.txt"));
            e.S.Queue = null;
            foreach (string id in new[] { "file.copy", "file.move", "file.delete", "file.deletePermanent", "queue.pauseAll", "queue.resumeAll", "queue.cancelAll" })
                Assert.False(e.R.CanExecute(id, e.C), id);
            Assert.True(e.R.CanExecute("file.rename", e.C));
        }

        // ---------- Umbenennen, Öffnen, Warteschlange, Befehlszeile ----------

        [Fact]
        public async Task FileCommands_Rename_BeginsInlineRename()
        {
            using var e = await Setup();
            Assert.True(e.Left.View.TrySelect("b.txt"));

            Assert.True(await e.Run("file.rename"));

            Assert.Equal(1, e.Ui.Count(nameof(IUiHost.BeginInlineRenameAsync)));
            Assert.True(File.Exists(e.T.P("L/b.txt")));
        }

        [Fact]
        public async Task FileCommands_MultiRename_AsksWithMarked_InPanelOrder_EnqueuesJob()
        {
            using var e = await Setup();
            e.Select("b.txt", "a.txt");
            e.Ui.MultiRenameAnswer = items => RenamePreview.Build(items, new RenameOptions { NameTemplate = "x[C]", CounterDigits = 2 }, e.Fs, _ => false);

            Assert.True(await e.Run("file.multiRename"));

            Assert.Equal(new[] { e.T.P("L/a.txt"), e.T.P("L/b.txt") }, Assert.Single(e.Ui.MultiRenameAsks).Select(i => i.Path));
            var job = Assert.IsType<RenameJob>(Assert.Single(e.Queue.Jobs));
            await job.Completion.WaitAsync(Timeout, Ct);
            Assert.Equal(JobState.Done, job.State);
            Assert.True(File.Exists(e.T.P("L/x01.txt")) && File.Exists(e.T.P("L/x02.txt")));
        }

        /// <summary>Wie im Explorer: F2 mit mehreren markierten benennt sie gemeinsam um (Mehrfach-Umbenennen statt Umbenennen in der Zeile).</summary>
        [Fact]
        public async Task FileCommands_Rename_SeveralMarked_AsksMultiRename()
        {
            using var e = await Setup();
            e.Select("a.txt", "b.txt");
            e.Ui.MultiRenameAnswer = _ => null;

            Assert.True(await e.Run("file.rename"));

            Assert.Equal(2, Assert.Single(e.Ui.MultiRenameAsks).Count);
            Assert.Equal(0, e.Ui.Count(nameof(IUiHost.BeginInlineRenameAsync)));
        }

        // ---------- Zwischenablage (Strg+X/C/V) ----------

        [Fact]
        public async Task Clipboard_CopyThenPaste_CopiesIntoActiveFolder_ClipboardStays()
        {
            using var e = await Setup();
            e.Select("a.txt", "sub");

            Assert.True(await e.Run("clip.copy"));
            Assert.Equal(new[] { e.T.P("L/sub"), e.T.P("L/a.txt") }, e.Ui.FileClip!.Paths);   // in der Reihenfolge des Panels (Ordner zuerst)
            Assert.False(e.Ui.FileClip.Cut);

            e.Ws.ActiveSide = Side.Right;
            Assert.True(await e.Run("clip.paste"));
            var job = Assert.IsType<CopyJob>(Assert.Single(await e.AllJobsDone()));
            Assert.Equal(JobState.Done, job.State);
            Assert.True(File.Exists(e.T.P("R/a.txt")) && File.Exists(e.T.P("R/sub/s.txt")));
            Assert.True(File.Exists(e.T.P("L/a.txt")));
            Assert.NotNull(e.Ui.FileClip);                    // Kopiertes bleibt zum nächsten Einfügen
        }

        [Fact]
        public async Task Clipboard_CutThenPaste_Moves_ClearsClipboard()
        {
            using var e = await Setup();
            e.Select("b.txt");

            Assert.True(await e.Run("clip.cut"));
            Assert.True(e.Ui.FileClip!.Cut);

            e.Ws.ActiveSide = Side.Right;
            Assert.True(await e.Run("clip.paste"));
            Assert.IsType<MoveJob>(Assert.Single(await e.AllJobsDone()));
            Assert.True(File.Exists(e.T.P("R/b.txt")));
            Assert.False(File.Exists(e.T.P("L/b.txt")));
            Assert.Null(e.Ui.FileClip);
        }

        [Fact]
        public async Task Clipboard_CutPasteIntoSameFolder_DoesNothing_EmptyClipboard_Hint()
        {
            using var e = await Setup();
            e.Select("b.txt");
            Assert.True(await e.Run("clip.cut"));

            Assert.True(await e.Run("clip.paste"));
            Assert.Empty(e.Queue.Jobs);
            Assert.Equal(L.T("Die ausgeschnittenen Einträge liegen schon in diesem Ordner."), e.Ui.Notes[^1].Message);

            e.Ui.FileClip = null;
            Assert.True(await e.Run("clip.paste"));
            Assert.Equal(L.T("Die Zwischenablage enthält keine Dateien."), e.Ui.Notes[^1].Message);
            Assert.Empty(e.Queue.Jobs);
        }

        [Fact]
        public async Task FileCommands_MultiRename_NothingToRename_HintInsteadOfDialog()
        {
            using var e = await Setup();
            e.Left.View.Cursor = 0;                           // ".."
            Assert.True(e.Left.View.Current!.IsParent);

            Assert.True(await e.Run("file.multiRename"));

            Assert.Empty(e.Ui.MultiRenameAsks);
            Assert.Equal((L.T("Nichts zum Umbenennen – erst Einträge markieren."), false), Assert.Single(e.Ui.Notes));
            Assert.Empty(e.Queue.Jobs);
        }

        [Fact]
        public async Task FileCommands_MultiRename_Cancelled_NoJob()
        {
            using var e = await Setup();
            Assert.True(e.Left.View.TrySelect("a.txt"));

            Assert.True(await e.Run("file.multiRename"));

            Assert.Single(e.Ui.MultiRenameAsks);
            Assert.Empty(e.Queue.Jobs);
            Assert.Empty(e.Ui.Notes);
        }

        [Fact]
        public async Task FileCommands_OpenDefault_OnFileOnly()
        {
            using var e = await Setup();
            Assert.True(e.Left.View.TrySelect("sub"));
            Assert.False(e.R.CanExecute("file.openDefault", e.C));

            Assert.True(e.Left.View.TrySelect("a.txt"));
            Assert.True(await e.Run("file.openDefault"));
            Assert.Equal(new[] { e.T.P("L/a.txt") }, e.Shell.Opened);
        }

        /// <summary>Standardprogramm für eine Datei eines hängenden Netzlaufwerks: der Befehl blockiert den Aufrufer (UI-Thread) nicht.</summary>
        [Fact]
        public async Task FileCommands_OpenDefault_HangingShell_DoesNotBlockCaller_ErrorIsNotified()
        {
            using var e = await Setup();
            using var gate = new ManualResetEventSlim(false);
            e.Shell.OpenGate = gate;
            Assert.True(e.Left.View.TrySelect("a.txt"));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            Task<bool> run = e.Run("file.openDefault");
            Assert.True(sw.ElapsedMilliseconds < 2000, $"file.openDefault blockierte {sw.ElapsedMilliseconds} ms");
            Assert.False(run.IsCompleted);
            gate.Set();
            Assert.True(await run.WaitAsync(Timeout, Ct));
            Assert.Equal(new[] { e.T.P("L/a.txt") }, e.Shell.Opened);

            e.Shell.OpenThrows = new FsException(FsError.NetworkUnreachable, e.T.P("L/a.txt"), "Netzwerkpfad nicht erreichbar");
            Assert.True(await e.Run("file.openDefault"));
            Assert.Equal(("Netzwerkpfad nicht erreichbar", true), Assert.Single(e.Ui.Notes));
        }

        [Fact]
        public async Task FileCommands_QueuePauseResumeCancelAll()
        {
            using var e = await Setup();
            Assert.False(e.R.CanExecute("queue.pauseAll", e.C));
            Assert.False(e.R.CanExecute("queue.resumeAll", e.C));
            Assert.False(e.R.CanExecute("queue.cancelAll", e.C));
            Func<JobContext, Task> loop = async ctx =>
            {
                while (true)
                {
                    await ctx.WaitIfPausedAsync();
                    await Task.Delay(2, ctx.Token);
                }
            };
            var a = new TestJob("a", loop);
            var b = new TestJob("b", loop);
            e.Queue.Enqueue(a);
            e.Queue.StartNow(b);

            Assert.True(e.R.CanExecute("queue.pauseAll", e.C));
            Assert.False(e.R.CanExecute("queue.resumeAll", e.C));
            Assert.True(await e.Run("queue.pauseAll"));
            Assert.Equal(new[] { JobState.Paused, JobState.Paused }, new[] { a.State, b.State });
            Assert.False(e.R.CanExecute("queue.pauseAll", e.C));
            Assert.True(e.R.CanExecute("queue.resumeAll", e.C));

            Assert.True(await e.Run("queue.resumeAll"));
            Assert.Equal(new[] { JobState.Running, JobState.Running }, new[] { a.State, b.State });

            Assert.True(await e.Run("queue.cancelAll"));
            await Task.WhenAll(a.Completion, b.Completion).WaitAsync(Timeout, Ct);
            Assert.Equal(new[] { JobState.Cancelled, JobState.Cancelled }, new[] { a.State, b.State });
            Assert.False(e.R.CanExecute("queue.cancelAll", e.C));
        }

        [Fact]
        public async Task FileCommands_RunCommandLine_RunsInActiveFolder()
        {
            using var e = await Setup();

            Assert.True(FileCommands.RunCommandLine(e.C, "  dir /b  "));
            Assert.Equal(("dir /b", e.T.P("L")), Assert.Single(e.Shell.Terminals));

            Assert.False(FileCommands.RunCommandLine(e.C, "   "));       // leer: nichts starten
            Assert.Single(e.Shell.Terminals);

            e.Shell.TerminalThrows = new FsException(FsError.NotFound, "wt.exe", "Terminal fehlt");
            Assert.False(FileCommands.RunCommandLine(e.C, "echo x"));
            Assert.Equal(("Terminal fehlt", true), Assert.Single(e.Ui.Notes));

            // über die Befehlsliste (ohne Text): nur in die Befehlszeile
            var def = e.R.All.Single(d => d.Id == "cmdline.run");
            Assert.False(def.InPalette);
            Assert.True(await e.Run("cmdline.run"));
            Assert.Equal(1, e.Ui.Count(nameof(IUiHost.FocusCommandLineAsync)));
        }
    }
}
