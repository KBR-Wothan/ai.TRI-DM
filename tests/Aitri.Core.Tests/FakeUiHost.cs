using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Aitri.Core.Tests
{
    /// <summary>Oberfläche für Befehlstests: zählt Aufrufe und liefert voreingestellte Antworten.</summary>
    public sealed class FakeUiHost : IUiHost
    {
        public List<string> Calls { get; } = new();
        public List<(string Message, bool Error)> Notes { get; } = new();
        public List<string?> CommandLineInserts { get; } = new();
        public List<Side> DriveSides { get; } = new();
        public List<bool> PatternModes { get; } = new();
        public List<CopyRequest> CopyProposals { get; } = new();

        public string? QuickJumpResult { get; set; }
        public string? DriveResult { get; set; }
        public string? PatternResult { get; set; }
        /// <summary>Antwort des Kopierdialogs auf den Vorschlag; Standard: unverändert bestätigen. Null = abgebrochen.</summary>
        public System.Func<CopyRequest, CopyRequest?> CopyAnswer { get; set; } = p => p;

        /// <summary>Rückfragen vor dem Löschen (Zusammenfassung, endgültig, ohne Papierkorb).</summary>
        public List<(DeleteSummary Summary, bool Permanent, bool NoRecycle)> DeleteConfirms { get; } = new();
        /// <summary>Antwort auf die Löschrückfrage; Standard: ja.</summary>
        public bool ConfirmDeleteResult { get; set; } = true;

        /// <summary>Namensabfragen (Titel, Vorbelegung); die Prüfung der letzten Abfrage steht in <see cref="NameValidator"/>.</summary>
        public List<(string Title, string Initial)> NameAsks { get; } = new();
        public System.Func<string, string?>? NameValidator { get; private set; }
        /// <summary>Der Hinweis jeder Namensabfrage (null = ohne), in derselben Reihenfolge wie <see cref="NameAsks"/>.</summary>
        public List<string?> NameHints { get; } = new();
        /// <summary>Eingegebener Name; null = abgebrochen.</summary>
        public string? NameResult { get; set; }

        public int Count(string call) => Calls.FindAll(c => c == call).Count;

        Task Done(string call) { Calls.Add(call); return Task.CompletedTask; }

        public Task ShowPaletteAsync() => Done(nameof(ShowPaletteAsync));
        public Task<string?> PickQuickJumpAsync() { Calls.Add(nameof(PickQuickJumpAsync)); return Task.FromResult(QuickJumpResult); }
        public Task EditFavoritesAsync() => Done(nameof(EditFavoritesAsync));
        public Task<string?> PickDriveAsync(Side side) { Calls.Add(nameof(PickDriveAsync)); DriveSides.Add(side); return Task.FromResult(DriveResult); }
        public Task<string?> AskPatternAsync(bool mark) { Calls.Add(nameof(AskPatternAsync)); PatternModes.Add(mark); return Task.FromResult(PatternResult); }
        public Task FocusPathEditAsync() => Done(nameof(FocusPathEditAsync));
        public Task ShowRecentFoldersAsync() => Done(nameof(ShowRecentFoldersAsync));
        public Task FocusCommandLineAsync(string? insert) { CommandLineInserts.Add(insert); return Done(nameof(FocusCommandLineAsync)); }
        /// <summary>Die Gruppe jedes Aufrufs von <see cref="ShowSettingsAsync"/> (null = ohne).</summary>
        public List<string?> SettingsGroups { get; } = new();
        public Task ShowSettingsAsync(string? group = null) { SettingsGroups.Add(group); return Done(nameof(ShowSettingsAsync)); }
        public Task ShowMcpSettingsAsync() => Done(nameof(ShowMcpSettingsAsync));
        public Task ShowMcpHistoryAsync() => Done(nameof(ShowMcpHistoryAsync));
        public Task ShowInfoAsync() => Done(nameof(ShowInfoAsync));
        public Task CheckUpdatesAsync() => Done(nameof(CheckUpdatesAsync));
        public Task ShowKeyMapAsync() => Done(nameof(ShowKeyMapAsync));
        public Task ShowQueueAsync() => Done(nameof(ShowQueueAsync));
        public Task ShowColumnsAsync() => Done(nameof(ShowColumnsAsync));
        public Task ShowContextMenuAsync() => Done(nameof(ShowContextMenuAsync));
        public Task<CopyRequest?> AskCopyAsync(CopyRequest proposal) { Calls.Add(nameof(AskCopyAsync)); CopyProposals.Add(proposal); return Task.FromResult(CopyAnswer(proposal)); }

        /// <summary>Vorschläge des Packdialogs; Antwort: <see cref="PackAnswer"/> (Standard: unverändert bestätigen, null = abgebrochen).</summary>
        public List<PackRequest> PackProposals { get; } = new();
        public System.Func<PackRequest, PackRequest?> PackAnswer { get; set; } = p => p;
        public Task<PackRequest?> AskPackAsync(PackRequest proposal) { Calls.Add(nameof(AskPackAsync)); PackProposals.Add(proposal); return Task.FromResult(PackAnswer(proposal)); }

        /// <summary>Vorschläge des Entpackdialogs; Antwort: <see cref="UnpackAnswer"/> (Standard: unverändert bestätigen, null = abgebrochen).</summary>
        public List<UnpackRequest> UnpackProposals { get; } = new();
        public System.Func<UnpackRequest, UnpackRequest?> UnpackAnswer { get; set; } = p => p;
        public Task<UnpackRequest?> AskUnpackAsync(UnpackRequest proposal) { Calls.Add(nameof(AskUnpackAsync)); UnpackProposals.Add(proposal); return Task.FromResult(UnpackAnswer(proposal)); }

        /// <summary>Vorschläge des Prüfsummen-Dialogs; Antwort: <see cref="ChecksumAnswer"/> (Standard: unverändert bestätigen, null = abgebrochen).</summary>
        public List<ChecksumRequest> ChecksumProposals { get; } = new();
        public System.Func<ChecksumRequest, ChecksumRequest?> ChecksumAnswer { get; set; } = p => p;
        public Task<ChecksumRequest?> AskChecksumAsync(ChecksumRequest proposal) { Calls.Add(nameof(AskChecksumAsync)); ChecksumProposals.Add(proposal); return Task.FromResult(ChecksumAnswer(proposal)); }

        /// <summary>Antwort auf „Prüfen oder Öffnen“ (Enter auf einer Prüfsummendatei); die Namen der gefragten Dateien in <see cref="ChecksumOpenAsked"/>.</summary>
        public ChecksumOpen? ChecksumOpenAnswer { get; set; } = ChecksumOpen.Verify;
        public List<string> ChecksumOpenAsked { get; } = new();
        public Task<ChecksumOpen?> AskChecksumOpenAsync(string fileName) { Calls.Add(nameof(AskChecksumOpenAsync)); ChecksumOpenAsked.Add(fileName); return Task.FromResult(ChecksumOpenAnswer); }

        /// <summary>Die Aufträge, deren Ergebnis gezeigt wurde.</summary>
        public List<ChecksumVerifyJob> ChecksumResults { get; } = new();
        public Task ShowChecksumResultAsync(ChecksumVerifyJob job) { Calls.Add(nameof(ShowChecksumResultAsync)); ChecksumResults.Add(job); return Task.CompletedTask; }

        public Task<bool> ConfirmDeleteAsync(DeleteSummary s, bool permanent, bool noRecycle)
        {
            Calls.Add(nameof(ConfirmDeleteAsync));
            DeleteConfirms.Add((s, permanent, noRecycle));
            return Task.FromResult(ConfirmDeleteResult);
        }

        public Task<string?> AskNameAsync(string title, string initial, System.Func<string, string?> validate, string? hint = null)
        {
            Calls.Add(nameof(AskNameAsync));
            NameAsks.Add((title, initial));
            NameHints.Add(hint);
            NameValidator = validate;
            return Task.FromResult(NameResult);
        }

        /// <summary>Gezeigte Eigenschaften von zip-Einträgen (Eintrag, Archiv).</summary>
        public List<(ZipNode Node, string DisplayPath)> ZipInfos { get; } = new();

        public Task ShowZipEntryInfoAsync(ZipNode node, string displayPath)
        {
            ZipInfos.Add((node, displayPath));
            return Done(nameof(ShowZipEntryInfoAsync));
        }

        /// <summary>Pfade der angeforderten Windows-Menüs („Weitere Optionen (Windows)“).</summary>
        public List<IReadOnlyList<string>> SystemMenus { get; } = new();

        /// <summary>Je angefordertem Windows-Menü: war es das Menü der freien Fläche eines Ordners?</summary>
        public List<bool> SystemMenuBackgrounds { get; } = new();

        public Task ShowSystemMenuAsync(IReadOnlyList<string> paths, bool background = false)
        {
            SystemMenus.Add(paths);
            SystemMenuBackgrounds.Add(background);
            return Done(nameof(ShowSystemMenuAsync));
        }

        /// <summary>Ja/Nein-Fragen (Text, Ja-Knopf, Nein-Knopf, Ja ist Standard).</summary>
        public List<(string Message, string Yes, string No, bool YesIsDefault)> Confirms { get; } = new();
        /// <summary>Antwort auf Ja/Nein-Fragen; Standard: nein.</summary>
        public bool ConfirmResult { get; set; }

        public Task<bool> ConfirmAsync(string message, string yes, string no, bool yesIsDefault)
        {
            Calls.Add(nameof(ConfirmAsync));
            Confirms.Add((message, yes, no, yesIsDefault));
            return Task.FromResult(ConfirmResult);
        }

        /// <summary>Rückfragen vor dem Rückgängigmachen (Aktion, Ergebnis der Vorprüfung).</summary>
        public List<(UndoAction Action, UndoCheck Check)> UndoConfirms { get; } = new();
        /// <summary>Antwort auf die Rückfrage vor dem Rückgängigmachen (gilt nur, wenn die Vorprüfung nichts fand); Standard: ja.</summary>
        public bool ConfirmUndoResult { get; set; } = true;

        public Task<bool> ConfirmUndoAsync(UndoAction a, UndoCheck check)
        {
            Calls.Add(nameof(ConfirmUndoAsync));
            UndoConfirms.Add((a, check));
            return Task.FromResult(ConfirmUndoResult && check.CanUndo);
        }

        /// <summary>Gezeigte Verläufe (neueste zuerst).</summary>
        public List<IReadOnlyList<(UndoAction Action, bool Undone)>> UndoPicks { get; } = new();
        /// <summary>Im Verlauf gewählte Aktion; null = abgebrochen.</summary>
        public UndoAction? PickUndoResult { get; set; }

        public Task<UndoAction?> PickUndoAsync(IReadOnlyList<(UndoAction Action, bool Undone)> recent)
        {
            Calls.Add(nameof(PickUndoAsync));
            UndoPicks.Add(recent);
            return Task.FromResult(PickUndoResult);
        }

        /// <summary>Gefragte Einträge des Mehrfach-Umbenennens.</summary>
        public List<IReadOnlyList<RenameItem>> MultiRenameAsks { get; } = new();
        /// <summary>Antwort des Mehrfach-Umbenennens auf die Einträge; Standard: abgebrochen.</summary>
        public System.Func<IReadOnlyList<RenameItem>, IReadOnlyList<RenameRow>?> MultiRenameAnswer { get; set; } = _ => null;

        public Task<IReadOnlyList<RenameRow>?> AskMultiRenameAsync(IReadOnlyList<RenameItem> items)
        {
            Calls.Add(nameof(AskMultiRenameAsync));
            MultiRenameAsks.Add(items);
            return Task.FromResult(MultiRenameAnswer(items));
        }

        /// <summary>Geöffnete eingebaute Betrachter (Dateien des Panels, Index der gezeigten).</summary>
        public List<(IReadOnlyList<string> Files, int Index)> ViewerOpens { get; } = new();
        /// <summary>Optionen der geöffneten Betrachter (Suchbegriff, Dokumentseiten), in derselben Reihenfolge wie <see cref="ViewerOpens"/>.</summary>
        public List<ViewerOptions?> ViewerOptionsSeen { get; } = new();

        public Task OpenViewerAsync(IReadOnlyList<string> panelFiles, int index, ViewerOptions? options = null)
        {
            Calls.Add(nameof(OpenViewerAsync));
            ViewerOpens.Add((panelFiles, index));
            ViewerOptionsSeen.Add(options);
            return Task.CompletedTask;
        }

        /// <summary>Vorschläge des Suchdialogs.</summary>
        public List<SearchQuery> SearchProposals { get; } = new();
        /// <summary>Antwort des Suchdialogs auf den Vorschlag; Standard: abgebrochen.</summary>
        public System.Func<SearchQuery, SearchQuery?> SearchAnswer { get; set; } = _ => null;

        public Task<SearchQuery?> AskSearchAsync(SearchQuery proposal)
        {
            Calls.Add(nameof(AskSearchAsync));
            SearchProposals.Add(proposal);
            return Task.FromResult(SearchAnswer(proposal));
        }

        /// <summary>Gezeigte Lückenlisten (die Suche des Listen-Tabs).</summary>
        public List<SearchSource> GapsShown { get; } = new();

        /// <summary>Ordner, für die ein Index angelegt werden sollte (<see cref="CreateIndexAsync"/>).</summary>
        public List<string> IndexCreated { get; } = new();

        public Task CreateIndexAsync(string folder)
        {
            Calls.Add(nameof(CreateIndexAsync));
            IndexCreated.Add(folder);
            return Task.CompletedTask;
        }

        public Task ShowGapsAsync(SearchSource s)
        {
            Calls.Add(nameof(ShowGapsAsync));
            GapsShown.Add(s);
            return Task.CompletedTask;
        }

        /// <summary>Vorschläge des Optionen-Overlays des Vergleichs.</summary>
        public List<CompareSettings> CompareProposals { get; } = new();
        /// <summary>Antwort des Optionen-Overlays; Standard: abgebrochen.</summary>
        public System.Func<CompareSettings, CompareOptions?> CompareAnswer { get; set; } = _ => null;
        /// <summary>Geöffnete Vergleichsansichten.</summary>
        public List<(string Left, string Right, CompareOptions Options)> ComparesShown { get; } = new();

        public Task<CompareOptions?> AskCompareAsync(CompareSettings s)
        {
            Calls.Add(nameof(AskCompareAsync));
            CompareProposals.Add(s);
            return Task.FromResult(CompareAnswer(s));
        }

        public Task ShowCompareAsync(string left, string right, CompareOptions o)
        {
            Calls.Add(nameof(ShowCompareAsync));
            ComparesShown.Add((left, right, o));
            return Task.CompletedTask;
        }

        /// <summary>Gezeigte Vorschauen des Angleichens.</summary>
        public List<(SyncSummary Summary, IReadOnlyList<SyncItem> Items)> SyncPreviews { get; } = new();
        /// <summary>Antwort der Vorschau des Angleichens; Standard: abgebrochen.</summary>
        public bool SyncAnswer { get; set; }

        public Task<bool> ConfirmSyncAsync(SyncSummary s, IReadOnlyList<SyncItem> items)
        {
            Calls.Add(nameof(ConfirmSyncAsync));
            SyncPreviews.Add((s, items));
            return Task.FromResult(SyncAnswer);
        }

        /// <summary>Rückfragen vor dem Senden an die KI (Funktion, Datenarten, Satz, erreichtes Limit, „nicht mehr fragen“ möglich).</summary>
        public List<(KiFeature Feature, KiData Sends, string Description, KiLimit? Limit, bool CanRemember)> KiConfirms { get; } = new();
        /// <summary>Antwort auf die Rückfrage vor dem Senden; Standard: abbrechen.</summary>
        public KiConsentChoice KiChoice { get; set; } = KiConsentChoice.Cancel;

        public Task<KiConsentChoice> ConfirmKiSendAsync(KiFeature f, KiData sends, string description, KiLimit? limitReached, bool canRemember)
        {
            Calls.Add(nameof(ConfirmKiSendAsync));
            KiConfirms.Add((f, sends, description, limitReached, canRemember));
            return Task.FromResult(KiChoice);
        }

        /// <summary>Geöffnete Job-Fenster (der übergebene Job, null = neuer Job).</summary>
        public List<InboxJob?> EditedJobs { get; } = new();
        /// <summary>Antwort des Job-Fensters: der gespeicherte Job; Standard: nichts gespeichert.</summary>
        public System.Func<InboxJob?, InboxJob?> EditJobAnswer { get; set; } = _ => null;

        public Task<InboxJob?> EditJobAsync(InboxJob? job)
        {
            Calls.Add(nameof(EditJobAsync));
            EditedJobs.Add(job);
            return Task.FromResult(EditJobAnswer(job));
        }

        /// <summary>Jobs, deren Absenderliste geöffnet wurde.</summary>
        public List<InboxJob> EditedSenders { get; } = new();

        public Task EditNamingAsync()
        {
            Calls.Add(nameof(EditNamingAsync));
            return Task.CompletedTask;
        }

        public Task EditSendersAsync(InboxJob job)
        {
            Calls.Add(nameof(EditSendersAsync));
            EditedSenders.Add(job);
            return Task.CompletedTask;
        }

        /// <summary>Geöffnete Belegeingang-Fenster (der gewünschte Job).</summary>
        public List<string?> OpenedInboxes { get; } = new();

        public Task OpenInboxAsync(string? jobName)
        {
            Calls.Add(nameof(OpenInboxAsync));
            OpenedInboxes.Add(jobName);
            return Task.CompletedTask;
        }

        public Task OpenOverviewsAsync()
        {
            Calls.Add(nameof(OpenOverviewsAsync));
            return Task.CompletedTask;
        }

        public Task OpenBestandAsync()
        {
            Calls.Add(nameof(OpenBestandAsync));
            return Task.CompletedTask;
        }

        public Task OpenPaymentsAsync()
        {
            Calls.Add(nameof(OpenPaymentsAsync));
            return Task.CompletedTask;
        }

        public Task OpenCheckAsync(IReadOnlyList<string> paths, bool startHints = false)
        {
            Calls.Add(nameof(OpenCheckAsync) + ":" + string.Join("|", paths) + (startHints ? " +hints" : ""));
            return Task.CompletedTask;
        }

        public Task OpenMirrorAsync(bool newJob = false)
        {
            Calls.Add(nameof(OpenMirrorAsync) + (newJob ? ":neu" : ""));
            return Task.CompletedTask;
        }

        public Task OpenBackupAsync(bool newJob = false)
        {
            Calls.Add(nameof(OpenBackupAsync) + (newJob ? ":neu" : ""));
            return Task.CompletedTask;
        }

        public Task OpenRestoreAsync()
        {
            Calls.Add(nameof(OpenRestoreAsync));
            return Task.CompletedTask;
        }

        public Task ImportLegacyAsync()
        {
            Calls.Add(nameof(ImportLegacyAsync));
            return Task.CompletedTask;
        }

        public Task OpenTasksAsync()
        {
            Calls.Add(nameof(OpenTasksAsync));
            return Task.CompletedTask;
        }

        /// <summary>Gezeigte Jobwahlen (die angebotenen Namen).</summary>
        public List<IReadOnlyList<string>> JobPicks { get; } = new();
        /// <summary>Antwort der Jobwahl; Standard: abgebrochen.</summary>
        public System.Func<IReadOnlyList<string>, string?> PickJobAnswer { get; set; } = _ => null;

        public Task<string?> PickJobAsync(IReadOnlyList<string> jobNames)
        {
            Calls.Add(nameof(PickJobAsync));
            JobPicks.Add(jobNames);
            return Task.FromResult(PickJobAnswer(jobNames));
        }

        /// <summary>Gefragte Vorautorisierungen „nur Senden“ (der Job).</summary>
        public List<InboxJob> Authorizations { get; } = new();
        /// <summary>Antwort der Vorautorisierung; Standard: abgebrochen.</summary>
        public bool AuthorizeResult { get; set; }

        public Task<bool> AuthorizeSendAsync(InboxJob job)
        {
            Calls.Add(nameof(AuthorizeSendAsync));
            Authorizations.Add(job);
            return Task.FromResult(AuthorizeResult);
        }

        /// <summary>Wartehinweise (Text), wie sie gezeigt würden; die Arbeit läuft mit <see cref="BusyToken"/>.</summary>
        public List<string> BusyTexts { get; } = new();
        /// <summary>Abbruch, den die Arbeit hinter einem Wartehinweis bekommt (wie „Abbrechen“ im Hinweis); Standard: keiner.</summary>
        public System.Threading.CancellationToken BusyToken { get; set; }

        public Task<T> RunCancelableAsync<T>(string busyText, System.Func<System.Threading.CancellationToken, Task<T>> work)
        {
            Calls.Add(nameof(RunCancelableAsync));
            BusyTexts.Add(busyText);
            return work(BusyToken);
        }

        /// <summary>Pfade, für die das Umbenennen in der Liste begann.</summary>
        public List<string> RenamePaths { get; } = new();

        public Task BeginInlineRenameAsync(string path)
        {
            RenamePaths.Add(path);
            return Done(nameof(BeginInlineRenameAsync));
        }

        public Task QuitAsync() => Done(nameof(QuitAsync));
        /// <summary>Texte, die in die Zwischenablage gelegt wurden.</summary>
        public List<string> Copied { get; } = new();
        /// <summary>Die Zwischenablage ist nicht erreichbar: <see cref="CopyTextAsync"/> wirft.</summary>
        public bool CopyFails { get; set; }
        public Task CopyTextAsync(string text)
        {
            if (CopyFails) throw new System.InvalidOperationException("Zwischenablage nicht erreichbar");
            Copied.Add(text);
            return Done(nameof(CopyTextAsync));
        }
        /// <summary>Datei-Zwischenablage (Strg+X/C/V); null: leer.</summary>
        public FileClipboard? FileClip { get; set; }
        public Task SetFileClipboardAsync(IReadOnlyList<string> paths, bool cut)
        {
            if (CopyFails) throw new System.InvalidOperationException("Zwischenablage nicht erreichbar");
            FileClip = new FileClipboard(paths.ToList(), cut);
            return Done(nameof(SetFileClipboardAsync));
        }
        public Task<FileClipboard?> GetFileClipboardAsync() => Task.FromResult(FileClip);
        public Task ClearClipboardAsync()
        {
            FileClip = null;
            return Done(nameof(ClearClipboardAsync));
        }
        /// <summary>Gestartete KI-Werkzeuge von Stand 4.1, in Reihenfolge.</summary>
        public List<KiTool> KiTools { get; } = new();
        public Task RunKiToolAsync(KiTool tool) { KiTools.Add(tool); return Done(nameof(RunKiToolAsync)); }
        public void Notify(string message, bool error = false) => Notes.Add((message, error));
    }
}
