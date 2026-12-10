using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Rückgängig: <c>undo.last</c> (Strg+Z / Cmd+Z) nimmt die neueste offene Aktion zurück, <c>undo.history</c> (nur Palette) zeigt den
    /// Verlauf zur Wahl. Ablauf: Journal lesen und vorprüfen (<see cref="UndoPlanner"/>) auf dem Thread-Pool, Rückfrage
    /// (<see cref="IUiHost.ConfirmUndoAsync"/>), dann ein <see cref="UndoJob"/> in die Warteschlange. Ohne Journal (Einstellungsort nicht
    /// beschreibbar) melden beide Befehle, dass Rückgängig nicht verfügbar ist, statt still nichts zu tun.
    /// </summary>
    public static class UndoCommands
    {
        const string FilesCat = "Dateien";
        /// <summary>So viele Aktionen zeigt der Verlauf höchstens (die neuesten).</summary>
        public const int HistorySize = 100;

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef("undo.last", "Rückgängig", FilesCat, ModifiesFiles: true, Keywords: "zurück widerrufen"), Always, UndoLastAsync);
            r.Add(new CommandDef("undo.history", "Rückgängig-Verlauf …", FilesCat, ModifiesFiles: true), Always, HistoryAsync);
        }

        static bool Always(CommandContext c) => true;

        static async Task UndoLastAsync(CommandContext c)
        {
            if (Unavailable(c, out UndoJournal journal)) return;
            IPlatform p = c.Platform;
            var (ok, found) = await Read(c, () =>
            {
                UndoAction? a = journal.LatestOpen();
                return a == null ? ((UndoAction Action, UndoCheck Check)?)null : (a, UndoPlanner.Check(p, a));
            });
            if (!ok) return;
            if (found is not { } f)
            {
                c.Ui.Notify(L.T("Nichts rückgängig zu machen"));
                return;
            }
            await ConfirmAndEnqueueAsync(c, journal, f.Action, f.Check);
        }

        static async Task HistoryAsync(CommandContext c)
        {
            if (Unavailable(c, out UndoJournal journal)) return;
            var (ok, recent) = await Read(c, () => journal.Recent(HistorySize));
            if (!ok) return;
            if (recent!.Count == 0)
            {
                c.Ui.Notify(L.T("Nichts rückgängig zu machen"));
                return;
            }
            UndoAction? chosen = await c.Ui.PickUndoAsync(recent);
            if (chosen == null) return;
            IPlatform p = c.Platform;
            var (checkedOk, check) = await Read(c, () => UndoPlanner.Check(p, chosen));
            if (checkedOk) await ConfirmAndEnqueueAsync(c, journal, chosen, check!);
        }

        /// <summary>Rückfrage; nur bestätigt und ohne Probleme kommt der Auftrag in die Warteschlange.</summary>
        static async Task ConfirmAndEnqueueAsync(CommandContext c, UndoJournal journal, UndoAction a, UndoCheck check)
        {
            JobQueue queue = c.Services.Queue!;
            // ein zweites Strg+Z, solange die Rücknahme derselben Aktion noch wartet oder läuft, nähme nichts mehr zurück
            if (queue.Jobs.Any(j => j is UndoJob u && !u.IsFinished && u.Action.Id == a.Id))
            {
                c.Ui.Notify(L.T("Diese Aktion wird schon rückgängig gemacht."));
                return;
            }
            if (!await c.Ui.ConfirmUndoAsync(a, check) || !check.CanUndo) return;
            queue.Enqueue(new UndoJob(c.Platform, journal, a));
        }

        /// <summary>Ohne Journal oder Warteschlange: Meldung, true.</summary>
        static bool Unavailable(CommandContext c, out UndoJournal journal)
        {
            journal = c.Services.Undo!;
            if (c.Services.Undo != null && c.Services.Queue != null) return false;
            c.Ui.Notify(L.T("Rückgängig ist nicht verfügbar – der Einstellungsort ist nicht beschreibbar."), error: true);
            return true;
        }

        /// <summary>
        /// Liest Journal bzw. Dateisystem auf dem Thread-Pool (nie auf dem UI-Thread); das Ergebnis kommt im Kontext des Aufrufers zurück.
        /// Ist das Journal nicht lesbar (Sperre, Rechte), kommt eine Meldung und Ok = false.
        /// </summary>
        static async Task<(bool Ok, T? Value)> Read<T>(CommandContext c, Func<T> read)
        {
            try
            {
                return (true, await Task.Run(read));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                c.Ui.Notify(L.F("Rückgängig-Verlauf nicht lesbar: {0}", e.Message), error: true);
                return (false, default);
            }
        }
    }
}
