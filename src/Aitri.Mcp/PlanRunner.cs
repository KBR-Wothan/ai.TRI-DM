using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Führt bestätigte Pläne aus bzw. lehnt sie ab (Planfenster, Konzept 5.6.5) – ohne eine Aktionsart im Einzelnen zu kennen (5.6.6): nur ein
    /// wartender Plan; nicht gewählte Aktionen werden „abgewählt“; jede gewählte wird vor dem Ausführen erneut geprüft
    /// (<see cref="IPlanActionKind.Check"/>; die Art prüft unmittelbar vor jeder Aktion noch einmal) und sonst mit Grund übersprungen; die übrigen
    /// führt ihre Art aus (in der Reihenfolge des Plans, je Art zusammen). Danach „ausgeführt“ (alle gewählten erledigt) oder „teilweise“,
    /// gespeichert; jede Entscheidung steht im Verlauf (über <see cref="PlanStore"/>). Läuft ganz auf dem Thread-Pool – auch aus dem UI-Thread
    /// aufrufbar.
    /// </summary>
    public sealed class PlanRunner(PlanStore store, IReadOnlyList<IPlanActionKind> kinds, Func<PlanContext> ctx)
    {
        /// <summary>Entscheidungen im Verlauf (dazu der Endstand <c>done</c>/<c>partial</c> und <c>expired</c> aus <see cref="PlanStore"/>).</summary>
        public const string Proposed = @"proposed", Executed = @"executed", Rejected = @"rejected";

        readonly object _sync = new();
        readonly ConcurrentDictionary<string, Plan> _live = new(StringComparer.Ordinal);

        /// <summary>
        /// Führt die Aktionen mit den Nummern in <paramref name="selected"/> aus. Kein wartender Plan (unbekannt, abgelaufen, abgelehnt, schon
        /// gelaufen): <see cref="InvalidOperationException"/> mit übersetzter Meldung, nichts geschieht. Keine Aktion gewählt = ablehnen.
        /// <paramref name="expected"/> (Planfenster): der <see cref="PlanStore.Fingerprint"/> des gezeigten Plans – hat sich der Plan seither
        /// geändert, ebenso <see cref="InvalidOperationException"/> und nichts geschieht (ausgeführt wird nur, was gezeigt wurde).
        /// </summary>
        public Task ExecuteAsync(string planId, IReadOnlySet<int> selected, CancellationToken ct, string? expected = null)
        {
            ArgumentNullException.ThrowIfNull(selected);
            return Task.Run(() => RunAsync(planId, selected, expected, ct), CancellationToken.None);
        }

        /// <summary>
        /// Der Stand der Aktionen eines Plans, der gerade läuft (je Aktion Ergebnis und Grund, nur im Speicher); null, wenn er nicht (mehr) läuft.
        /// Für den Fortschritt im Planfenster – greift auf keine Datei zu.
        /// </summary>
        public IReadOnlyList<(ActionOutcome Outcome, string? Reason)>? Progress(string planId)
        {
            if (planId == null || !_live.TryGetValue(planId, out Plan? plan)) return null;
            return plan.Actions.Select(a => (a.Outcome, a.Reason)).ToList();
        }

        /// <summary>Eine Aktion zum Anzeigen über ihre Art; eine unbekannte Art oder ein Fehler der Art: nur die Art, ohne Quelle.</summary>
        public PlanActionView Describe(PlanAction a, PlanContext context)
        {
            ArgumentNullException.ThrowIfNull(a);
            try
            {
                return KindOf(a)?.Describe(a, context) ?? new PlanActionView(a.Kind, "", null, null);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceError(@"PlanRunner: describe " + e.GetType().Name);
                return new PlanActionView(a.Kind, "", null, null);
            }
        }

        async Task RunAsync(string planId, IReadOnlySet<int> selected, string? expected, CancellationToken ct)
        {
            Plan plan;
            lock (_sync)
            {
                plan = Claim(planId);
                if (expected != null && !string.Equals(PlanStore.Fingerprint(plan), expected, StringComparison.Ordinal))
                    throw new InvalidOperationException(L.T("Der Plan hat sich seit der Anzeige geändert – nichts ausgeführt. Bitte erneut prüfen."));
                if (!selected.Any(i => i >= 0 && i < plan.Actions.Count))
                {
                    RejectClaimed(plan);
                    return;
                }
                plan.State = PlanState.Running;
                for (int i = 0; i < plan.Actions.Count; i++)
                {
                    PlanAction a = plan.Actions[i];
                    a.Selected = selected.Contains(i);
                    a.Outcome = a.Selected ? ActionOutcome.Pending : ActionOutcome.Deselected;
                    a.Reason = null;
                }
                store.Save(plan);
                _live[plan.Id] = plan;
            }
            store.Log(plan, Executed);
            try
            {
                PlanContext context = ctx();
                var chosen = new List<PlanAction>();
                foreach (PlanAction a in plan.Actions.Where(a => a.Selected))
                {
                    IPlanActionKind? kind = KindOf(a);
                    string? reason = kind == null ? L.T("Unbekannte Aktionsart – nicht ausgeführt") : SafeCheck(kind, a, context);
                    if (reason == null)
                    {
                        chosen.Add(a);
                        continue;
                    }
                    a.Outcome = kind == null ? ActionOutcome.Failed : ActionOutcome.Skipped;
                    a.Reason = reason;
                }
                foreach (IGrouping<string, PlanAction> group in chosen.GroupBy(a => a.Kind, StringComparer.Ordinal))
                {
                    if (ct.IsCancellationRequested) break;
                    await KindOf(group.First())!.ExecuteAsync(plan, group.ToList(), context, ct).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // bewusst jede Ausnahme: der Plan bleibt nie „läuft“
                Trace.TraceError(@"PlanRunner: " + e.GetType().Name);
            }
            finally
            {
                foreach (PlanAction a in plan.Actions)
                {
                    if (a.Outcome != ActionOutcome.Pending) continue;
                    a.Outcome = ActionOutcome.Failed;
                    a.Reason = PlanText.Cancelled;
                }
                plan.State = plan.Actions.Where(a => a.Selected).All(a => a.Outcome == ActionOutcome.Done) ? PlanState.Done : PlanState.Partial;
                try
                {
                    lock (_sync) store.Save(plan);
                }
                finally
                {
                    _live.TryRemove(plan.Id, out _);
                }
                store.Log(plan, PlanText.State(plan.State));
            }
        }

        /// <summary>Lehnt einen wartenden Plan ab: nichts wird geändert, alle Aktionen „abgewählt“. Kein wartender Plan: <see cref="InvalidOperationException"/>.</summary>
        public void Reject(string planId)
        {
            lock (_sync) RejectClaimed(Claim(planId));
        }

        void RejectClaimed(Plan plan)
        {
            plan.State = PlanState.Rejected;
            foreach (PlanAction a in plan.Actions)
            {
                a.Selected = false;
                a.Outcome = ActionOutcome.Deselected;
            }
            store.Save(plan);
            store.Log(plan, Rejected);
        }

        /// <summary>Der Plan, wenn er wartet (abgelaufene sind dabei schon „abgelaufen“); sonst die Ausnahme mit dem Grund.</summary>
        Plan Claim(string planId)
        {
            Plan? plan = store.Get(planId) ?? throw new InvalidOperationException(L.T("Plan nicht gefunden."));
            if (plan.State != PlanState.Waiting)
                throw new InvalidOperationException(plan.State == PlanState.Expired ? L.T("Der Plan ist abgelaufen.") : L.T("Der Plan wartet nicht mehr auf Bestätigung."));
            return plan;
        }

        IPlanActionKind? KindOf(PlanAction a) => kinds.FirstOrDefault(k => string.Equals(k.Kind, a.Kind, StringComparison.Ordinal));

        static string? SafeCheck(IPlanActionKind kind, PlanAction a, PlanContext context)
        {
            try
            {
                return kind.Check(a, context);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceError(@"PlanRunner: check " + e.GetType().Name);
                return L.T("Fehler beim Ausführen");
            }
        }
    }
}
