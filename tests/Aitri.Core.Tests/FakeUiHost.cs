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

        public int Count(string call) => Calls.FindAll(c => c == call).Count;

        Task Done(string call) { Calls.Add(call); return Task.CompletedTask; }

        public Task ShowPaletteAsync() => Done(nameof(ShowPaletteAsync));
        public Task<string?> PickQuickJumpAsync() { Calls.Add(nameof(PickQuickJumpAsync)); return Task.FromResult(QuickJumpResult); }
        public Task EditFavoritesAsync() => Done(nameof(EditFavoritesAsync));
        public Task<string?> PickDriveAsync(Side side) { Calls.Add(nameof(PickDriveAsync)); DriveSides.Add(side); return Task.FromResult(DriveResult); }
        public Task<string?> AskPatternAsync(bool mark) { Calls.Add(nameof(AskPatternAsync)); PatternModes.Add(mark); return Task.FromResult(PatternResult); }
        public Task FocusPathEditAsync() => Done(nameof(FocusPathEditAsync));
        public Task FocusCommandLineAsync(string? insert) { CommandLineInserts.Add(insert); return Done(nameof(FocusCommandLineAsync)); }
        public Task ShowSettingsAsync() => Done(nameof(ShowSettingsAsync));
        public Task ShowKeyMapAsync() => Done(nameof(ShowKeyMapAsync));
        public Task ShowQueueAsync() => Done(nameof(ShowQueueAsync));
        public Task ShowColumnsAsync() => Done(nameof(ShowColumnsAsync));
        public Task<CopyRequest?> AskCopyAsync(CopyRequest proposal) { Calls.Add(nameof(AskCopyAsync)); CopyProposals.Add(proposal); return Task.FromResult(CopyAnswer(proposal)); }
        public Task QuitAsync() => Done(nameof(QuitAsync));
        public void Notify(string message, bool error = false) => Notes.Add((message, error));
    }
}
