using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Führt eine Vorschau des Mehrfach-Umbenennens (<see cref="RenamePreview"/>) aus: alle Zeilen mit <see cref="RenameState.Ok"/> gemeinsam
    /// über <see cref="RenameBatch"/> (Tausch und Ringe über Zwischennamen; scheitert ein Schritt, kommen alle auf ihre Ursprungsnamen zurück,
    /// dann die übliche Rückfrage – Wiederholen beginnt neu). Zeilen mit Konflikten werden schon beim Anlegen abgelehnt
    /// (<see cref="ArgumentException"/>), ebenso ein neuer Name, der kein gültiger Name ist.
    /// Mit Journal eine Rückgängig-Aktion für den ganzen Lauf: je Eintrag, der an seinem Ziel steht, ein Schritt
    /// <see cref="UndoStepKind.Renamed"/> alt → neu (nie mit Zwischennamen), Stempel am Ziel nach dem Lauf.
    /// </summary>
    public sealed class RenameJob : Job
    {
        readonly IPlatform _platform;
        readonly UndoJournal? _journal;
        readonly (string From, string To)[] _pairs;

        public RenameJob(IPlatform p, IReadOnlyList<RenameRow> rows, UndoJournal? journal)
        {
            _platform = p;
            _journal = journal;
            var pairs = new List<(string From, string To)>();
            foreach (RenameRow r in rows)
            {
                if (r.State is RenameState.Invalid or RenameState.Duplicate or RenameState.Exists)
                    throw new ArgumentException(L.F("Die Vorschau hat Konflikte: {0} – {1}", r.Item.Path, r.Message ?? r.State.ToString()), nameof(rows));
                if (r.State != RenameState.Ok || string.Equals(FsPath.Name(r.Item.Path), r.NewName, StringComparison.Ordinal)) continue;
                string? dir = FsPath.Parent(r.Item.Path);
                string? invalid = dir == null ? L.T("Ein Laufwerk kann nicht umbenannt werden.") : FileOps.CheckName(p.Fs, r.NewName);
                if (invalid != null) throw new ArgumentException(L.F("Die Vorschau hat Konflikte: {0} – {1}", r.Item.Path, invalid), nameof(rows));
                pairs.Add((r.Item.Path, FsPath.Combine(dir!, r.NewName)));
            }
            _pairs = pairs.ToArray();
        }

        public override string Title => L.F("Mehrfach-Umbenennen ({0})", _pairs.Length);

        IReadOnlyList<PathChange> _changes = [];

        /// <summary>Nach dem Lauf (auch nach Fehler oder Abbruch): je Eintrag, der an seinem Ziel steht, alt → neu.</summary>
        public override IReadOnlyList<PathChange> PathChanges => System.Threading.Volatile.Read(ref _changes);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            if (_pairs.Length == 0) return;
            await ctx.WaitIfPausedAsync().ConfigureAwait(false);       // nur vorher: mitten im Lauf stünden Zwischennamen
            var batch = new RenameBatch(_platform.Fs, _pairs);
            var errors = new JobErrors(this, ctx, _platform.Shell);
            ctx.Report(p =>
            {
                p.FilesTotal = _pairs.Length;
                p.CurrentFile = FsPath.Parent(_pairs[0].From) ?? "";
            });
            try
            {
                await batch.RunAsync(this, ctx, errors, n => ctx.Report(p => p.FilesDone = n)).ConfigureAwait(false);
            }
            finally
            {
                // auch nach Fehler oder Abbruch: was an seinem Ziel steht (sonst ist alles zurückgesetzt)
                var undo = new UndoRecorder(_journal, Title, UndoRecorder.UserOrigin);
                var changes = new List<PathChange>();
                for (int i = 0; i < batch.Count; i++)
                {
                    if (!batch.Arrived(i)) continue;
                    undo.AddAt(_platform.Fs, UndoStepKind.Renamed, _pairs[i].From, _pairs[i].To);
                    changes.Add(new PathChange(_pairs[i].From, _pairs[i].To));
                }
                System.Threading.Volatile.Write(ref _changes, changes);
                undo.Commit(this, FsPath.Parent(_pairs[0].From) ?? _pairs[0].From);
            }
        }
    }
}
