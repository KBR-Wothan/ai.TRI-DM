using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Rückgängig: <c>undo.last</c> (Strg+Z / Cmd+Z) nimmt die neueste offene Aktion zurück, die sich zurücknehmen lässt, <c>undo.history</c>
    /// (nur Palette) zeigt den Verlauf zur Wahl. Ablauf: Journal lesen und vorprüfen (<see cref="UndoPlanner"/>) auf dem Thread-Pool, Rückfrage
    /// (<see cref="IUiHost.ConfirmUndoAsync"/>), dann ein <see cref="UndoJob"/> in die Warteschlange. Ohne Journal (Einstellungsort nicht
    /// beschreibbar) melden beide Befehle, dass Rückgängig nicht verfügbar ist, statt still nichts zu tun.
    /// <list type="bullet">
    /// <item>Die Vorprüfung ist abbrechbar (bis in den Baumdurchlauf großer Ordner, z. B. auf einem NAS): dauert sie länger als 300 ms, zeigt die
    /// Oberfläche einen Wartehinweis mit „Abbrechen“ (Esc, <see cref="IUiHost.RunCancelableAsync{T}"/>); abgebrochen wird nichts bewegt.</item>
    /// <item>Solange eine Vorprüfung oder Rückfrage läuft, startet ein zweites Strg+Z (oder der Verlauf) keine zweite – Hinweis „Rückgängig wird
    /// schon geprüft.“.</item>
    /// <item>Strg+Z überspringt offene Aktionen, die sich nicht zurücknehmen lassen (z. B. ein neuer Ordner auf einem Laufwerk ohne Papierkorb, der
    /// nach der Rücknahme der Ablage stehen blieb) und solche, deren Rücknahme schon wartet oder läuft, und bietet die neueste an, die geht; die
    /// Rückfrage nennt die übersprungenen und hat dann „Abbrechen“ als Standard. Geht keine, zeigt sie die neueste mit ihren Problemen (nur
    /// „Schließen“) bzw. meldet, dass sie schon zurückgenommen wird.</item>
    /// </list>
    /// Nach der Rückfrage prüft der <see cref="UndoJob"/> wie bisher erneut, bevor er etwas bewegt.
    /// </summary>
    public static class UndoCommands
    {
        const string FilesCat = "Dateien";
        /// <summary>So viele Aktionen zeigt der Verlauf höchstens (die neuesten); so viele offene prüft Strg+Z höchstens.</summary>
        public const int HistorySize = 100;

        /// <summary>Journale, für die gerade eine Vorprüfung oder Rückfrage läuft (je Laufzeit ein Journal).</summary>
        static readonly ConditionalWeakTable<UndoJournal, object> Checking = new();

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef("undo.last", "Rückgängig", FilesCat, ModifiesFiles: true, Keywords: "zurück widerrufen"), Always, UndoLastAsync);
            r.Add(new CommandDef("undo.history", "Rückgängig-Verlauf …", FilesCat, ModifiesFiles: true), Always, HistoryAsync);
        }

        static bool Always(CommandContext c) => true;

        static Task UndoLastAsync(CommandContext c) => GuardedAsync(c, UndoLastCoreAsync);

        static Task HistoryAsync(CommandContext c) => GuardedAsync(c, HistoryCoreAsync);

        /// <summary>Ohne Journal: Meldung. Läuft für dieses Journal schon eine Vorprüfung oder Rückfrage: Hinweis, keine zweite.</summary>
        static async Task GuardedAsync(CommandContext c, Func<CommandContext, UndoJournal, Task> run)
        {
            if (Unavailable(c, out UndoJournal journal)) return;
            lock (Checking)
            {
                if (Checking.TryGetValue(journal, out _))
                {
                    c.Ui.Notify(L.T("Rückgängig wird schon geprüft."));
                    return;
                }
                Checking.Add(journal, new object());
            }
            try
            {
                await run(c, journal);
            }
            catch (OperationCanceledException)
            {
                c.Ui.Notify(L.T("Rückgängig abgebrochen – nichts verändert."));
            }
            finally
            {
                lock (Checking) Checking.Remove(journal);
            }
        }

        static async Task UndoLastCoreAsync(CommandContext c, UndoJournal journal)
        {
            IPlatform p = c.Platform;
            // Aktionen, deren Rücknahme schon wartet oder läuft (UI-Thread: die Warteschlange gehört ihm)
            var inFlight = c.Services.Queue!.Jobs.OfType<UndoJob>().Where(u => !u.IsFinished).Select(u => u.Action.Id).ToHashSet();
            var (ok, found) = await ReadAsync(c, ct => Task.Run(() => FindUndoable(p, journal, inFlight, ct), ct));
            if (!ok) return;
            switch (found)
            {
                case null:
                    c.Ui.Notify(L.T("Nichts rückgängig zu machen"));
                    return;
                case { Action: null }:
                    c.Ui.Notify(L.T("Diese Aktion wird schon rückgängig gemacht."));
                    return;
                default:
                    await ConfirmAndEnqueueAsync(c, journal, found.Action, found.Check!);
                    return;
            }
        }

        /// <summary>Ergebnis der Suche von Strg+Z: die angebotene Aktion mit ihrer Prüfung; Action null = die neueste wird schon zurückgenommen.</summary>
        sealed record Found(UndoAction? Action, UndoCheck? Check);

        /// <summary>
        /// Die neueste offene Aktion, die sich zurücknehmen lässt (geprüft werden höchstens <see cref="HistorySize"/> offene), mit ihrer Prüfung;
        /// die übersprungenen neueren stehen als Hinweise darin (<see cref="UndoCheck.Skipped"/>): solche, deren Rücknahme schon wartet oder läuft
        /// (<paramref name="inFlight"/>, ohne Vorprüfung), und solche, deren Vorprüfung scheitert. Geht keine: wird die neueste schon
        /// zurückgenommen, Action null; sonst die neueste prüfbare mit ihren Problemen (und, gab es ältere, als letzte Problemzeile dem Hinweis,
        /// dass auch keine ältere geht). Keine offene: null. Liest Journal und Dateisystem – nie auf dem UI-Thread.
        /// </summary>
        static Found? FindUndoable(IPlatform p, UndoJournal journal, IReadOnlySet<Guid> inFlight, CancellationToken ct)
        {
            List<UndoAction> open = journal.Recent(int.MaxValue).Where(x => !x.Undone).Select(x => x.Action).Take(HistorySize).ToList();
            if (open.Count == 0) return null;
            var skipped = new List<string>();
            (UndoAction Action, UndoCheck Check)? blocked = null;
            foreach (UndoAction a in open)
            {
                ct.ThrowIfCancellationRequested();
                if (inFlight.Contains(a.Id))
                {
                    skipped.Add(L.F("Übersprungen, wird schon rückgängig gemacht: „{0}“", a.Title));
                    continue;
                }
                UndoCheck check = UndoPlanner.Check(p, a, ct);
                if (check.CanUndo)
                    return new Found(a, skipped.Count == 0 ? check : check with { Notes = skipped.Concat(check.Notes).ToArray(), Skipped = skipped.Count });
                blocked ??= (a, check);
                skipped.Add(L.F("Übersprungen, lässt sich nicht rückgängig machen: „{0}“ – {1}", a.Title, check.Problems.FirstOrDefault() ?? ""));
            }
            if (inFlight.Contains(open[0].Id) || blocked is not { } b) return new Found(null, null);
            return open.Count == 1 ? new Found(b.Action, b.Check)
                : new Found(b.Action, b.Check with { Problems = b.Check.Problems.Append(L.T("Auch keine ältere offene Aktion lässt sich rückgängig machen.")).ToArray() });
        }

        static async Task HistoryCoreAsync(CommandContext c, UndoJournal journal)
        {
            var (ok, recent) = await ReadAsync(c, _ => Task.Run(() => journal.Recent(HistorySize)), hint: false);
            if (!ok) return;
            if (recent!.Count == 0)
            {
                c.Ui.Notify(L.T("Nichts rückgängig zu machen"));
                return;
            }
            UndoAction? chosen = await c.Ui.PickUndoAsync(recent);
            if (chosen == null) return;
            IPlatform p = c.Platform;
            var (checkedOk, check) = await ReadAsync(c, ct => Task.Run(() => UndoPlanner.Check(p, chosen, ct), ct));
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
        /// Liest Journal bzw. Dateisystem auf dem Thread-Pool (nie auf dem UI-Thread); das Ergebnis kommt im Kontext des Aufrufers zurück. Mit
        /// <paramref name="hint"/> über <see cref="IUiHost.RunCancelableAsync{T}"/> (Wartehinweis mit „Abbrechen“ nach 300 ms; abgebrochen:
        /// <see cref="OperationCanceledException"/>). Ist das Journal nicht lesbar (Sperre, Rechte), kommt eine Meldung und Ok = false.
        /// </summary>
        static async Task<(bool Ok, T? Value)> ReadAsync<T>(CommandContext c, Func<CancellationToken, Task<T>> read, bool hint = true)
        {
            try
            {
                T value = hint ? await c.Ui.RunCancelableAsync(L.T("Rückgängig wird geprüft …"), read) : await read(CancellationToken.None);
                return (true, value);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                c.Ui.Notify(L.F("Rückgängig-Verlauf nicht lesbar: {0}", e.Message), error: true);
                return (false, default);
            }
        }
    }
}
