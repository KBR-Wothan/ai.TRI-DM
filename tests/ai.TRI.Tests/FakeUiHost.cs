using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Aitri.Tests
{
    /// <summary>Oberfläche für Tests der Tastenweiterleitung: zählt Aufrufe, alle Dialoge brechen ab.</summary>
    sealed class FakeUiHost : IUiHost
    {
        public List<string> Calls { get; } = new();

        public int Count(string call) => Calls.FindAll(c => c == call).Count;

        Task Done(string call) { Calls.Add(call); return Task.CompletedTask; }

        Task<T?> None<T>(string call) { Calls.Add(call); return Task.FromResult<T?>(default); }

        public Task ShowPaletteAsync() => Done(nameof(ShowPaletteAsync));
        public Task<string?> PickQuickJumpAsync() => None<string>(nameof(PickQuickJumpAsync));
        public Task EditFavoritesAsync() => Done(nameof(EditFavoritesAsync));
        public Task<string?> PickDriveAsync(Side side) => None<string>(nameof(PickDriveAsync));
        public Task<string?> AskPatternAsync(bool mark) => None<string>(nameof(AskPatternAsync));
        public Task FocusPathEditAsync() => Done(nameof(FocusPathEditAsync));
        public Task ShowRecentFoldersAsync() => Done(nameof(ShowRecentFoldersAsync));
        public Task FocusCommandLineAsync(string? insert) => Done(nameof(FocusCommandLineAsync));
        public Task ShowSettingsAsync(string? group = null) => Done(nameof(ShowSettingsAsync));
        public Task ShowMcpSettingsAsync() => Done(nameof(ShowMcpSettingsAsync));
        public Task ShowMcpHistoryAsync() => Done(nameof(ShowMcpHistoryAsync));
        public Task ShowInfoAsync() => Done(nameof(ShowInfoAsync));
        public Task CheckUpdatesAsync() => Done(nameof(CheckUpdatesAsync));
        public Task ShowKeyMapAsync() => Done(nameof(ShowKeyMapAsync));
        public Task ShowQueueAsync() => Done(nameof(ShowQueueAsync));
        public Task ShowColumnsAsync() => Done(nameof(ShowColumnsAsync));
        public Task ShowContextMenuAsync() => Done(nameof(ShowContextMenuAsync));
        public Task<CopyRequest?> AskCopyAsync(CopyRequest proposal) => None<CopyRequest>(nameof(AskCopyAsync));
        public Task<PackRequest?> AskPackAsync(PackRequest proposal) => None<PackRequest>(nameof(AskPackAsync));
        public Task<UnpackRequest?> AskUnpackAsync(UnpackRequest proposal) => None<UnpackRequest>(nameof(AskUnpackAsync));
        public Task<ChecksumRequest?> AskChecksumAsync(ChecksumRequest proposal) => None<ChecksumRequest>(nameof(AskChecksumAsync));
        public Task<ChecksumOpen?> AskChecksumOpenAsync(string fileName) { Calls.Add(nameof(AskChecksumOpenAsync)); return Task.FromResult<ChecksumOpen?>(null); }
        public Task ShowChecksumResultAsync(ChecksumVerifyJob job) => Done(nameof(ShowChecksumResultAsync));
        public Task<bool> ConfirmDeleteAsync(DeleteSummary s, bool permanent, bool noRecycle) { Calls.Add(nameof(ConfirmDeleteAsync)); return Task.FromResult(false); }
        public Task<string?> AskNameAsync(string title, string initial, Func<string, string?> validate, string? hint = null) => None<string>(nameof(AskNameAsync));
        public Task ShowZipEntryInfoAsync(ZipNode node, string displayPath) => Done(nameof(ShowZipEntryInfoAsync));
        public Task ShowSystemMenuAsync(IReadOnlyList<string> paths, bool background = false) => Done(nameof(ShowSystemMenuAsync));
        public Task<bool> ConfirmUndoAsync(UndoAction a, UndoCheck check) { Calls.Add(nameof(ConfirmUndoAsync)); return Task.FromResult(false); }
        public Task<UndoAction?> PickUndoAsync(IReadOnlyList<(UndoAction Action, bool Undone)> recent) => None<UndoAction>(nameof(PickUndoAsync));
        public Task<IReadOnlyList<RenameRow>?> AskMultiRenameAsync(IReadOnlyList<RenameItem> items) => None<IReadOnlyList<RenameRow>>(nameof(AskMultiRenameAsync));
        public Task BeginInlineRenameAsync(string path) => Done(nameof(BeginInlineRenameAsync));
        public Task OpenViewerAsync(IReadOnlyList<string> panelFiles, int index, ViewerOptions? options = null) => Done(nameof(OpenViewerAsync));
        public Task<SearchQuery?> AskSearchAsync(SearchQuery proposal) => None<SearchQuery>(nameof(AskSearchAsync));
        public Task<CompareOptions?> AskCompareAsync(CompareSettings s) => None<CompareOptions>(nameof(AskCompareAsync));
        public Task ShowCompareAsync(string left, string right, CompareOptions o) => Done(nameof(ShowCompareAsync));
        public Task<bool> ConfirmSyncAsync(SyncSummary s, IReadOnlyList<SyncItem> items) { Calls.Add(nameof(ConfirmSyncAsync)); return Task.FromResult(false); }
        public Task ShowGapsAsync(SearchSource s) => Done(nameof(ShowGapsAsync));
        public Task CreateIndexAsync(string folder) => Done(nameof(CreateIndexAsync));
        public Task<bool> ConfirmAsync(string message, string yes, string no, bool yesIsDefault) { Calls.Add(nameof(ConfirmAsync)); return Task.FromResult(false); }
        public Task<KiConsentChoice> ConfirmKiSendAsync(KiFeature f, KiData sends, string description, KiLimit? limitReached, bool canRemember)
        { Calls.Add(nameof(ConfirmKiSendAsync)); return Task.FromResult(KiConsentChoice.Cancel); }
        public Task<InboxJob?> EditJobAsync(InboxJob? job) => None<InboxJob>(nameof(EditJobAsync));
        public Task EditNamingAsync() => Done(nameof(EditNamingAsync));
        public Task EditSendersAsync(InboxJob job) => Done(nameof(EditSendersAsync));
        public Task OpenInboxAsync(string? jobName) => Done(nameof(OpenInboxAsync));
        public Task OpenTasksAsync() => Done(nameof(OpenTasksAsync));
        public Task OpenOverviewsAsync() => Done(nameof(OpenOverviewsAsync));
        public Task OpenBestandAsync() => Done(nameof(OpenBestandAsync));
        public Task OpenPaymentsAsync() => Done(nameof(OpenPaymentsAsync));
        public Task OpenCheckAsync(IReadOnlyList<string> paths, bool startHints = false) => Done(nameof(OpenCheckAsync));
        public Task OpenMirrorAsync(bool newJob = false) => Done(nameof(OpenMirrorAsync));
        public Task OpenBackupAsync(bool newJob = false) => Done(nameof(OpenBackupAsync) + (newJob ? ":neu" : ""));
        public Task OpenRestoreAsync() => Done(nameof(OpenRestoreAsync));
        public Task ImportLegacyAsync() => Done(nameof(ImportLegacyAsync));
        public Task<string?> PickJobAsync(IReadOnlyList<string> jobNames) => None<string>(nameof(PickJobAsync));
        public Task<bool> AuthorizeSendAsync(InboxJob job) { Calls.Add(nameof(AuthorizeSendAsync)); return Task.FromResult(false); }
        public Task<T> RunCancelableAsync<T>(string busyText, Func<System.Threading.CancellationToken, Task<T>> work)
        {
            Calls.Add(nameof(RunCancelableAsync));
            return work(System.Threading.CancellationToken.None);
        }
        public Task QuitAsync() => Done(nameof(QuitAsync));
        public Task CopyTextAsync(string text) => Done(nameof(CopyTextAsync));
        public Task RunKiToolAsync(KiTool tool) => Done(nameof(RunKiToolAsync) + ": " + tool);
        public void Notify(string message, bool error = false) => Calls.Add(nameof(Notify) + ": " + message);
    }
}
