using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Aitri
{
    /// <summary>Ein Pfad, den ai.TRI selbst geändert hat: <paramref name="From"/> liegt jetzt unter <paramref name="To"/>; To null = entfernt.</summary>
    public sealed record PathChange(string From, string? To);

    /// <summary>
    /// Pfadänderungen durch ai.TRI selbst (Aufträge, Umbenennen in der Liste) für die Listen-Tabs, die keine Ordnerüberwachung haben: sie
    /// führen gelöschte, verschobene und umbenannte Einträge nach (<see cref="Workspace.ApplyPathChanges"/>). Änderungen durch andere
    /// Programme erscheinen dort erst beim Neuladen.
    /// </summary>
    public sealed class OwnChanges
    {
        readonly object _lock = new();
        readonly HashSet<Guid> _reported = new();

        /// <summary>Feuert auf dem Thread des Aufrufers von <see cref="Report"/> (bei Aufträgen: deren Thread).</summary>
        public event Action<IReadOnlyList<PathChange>>? Changed;

        /// <summary>Meldet Änderungen (leer: nichts). Ein fehlerhafter Beobachter stört weder die übrigen noch den Aufrufer.</summary>
        public void Report(IReadOnlyList<PathChange> changes)
        {
            if (changes.Count == 0) return;
            Action<IReadOnlyList<PathChange>>? h = Changed;
            if (h == null) return;
            foreach (Action<IReadOnlyList<PathChange>> one in h.GetInvocationList())
            {
                try { one(changes); }
                catch (Exception ex) { Trace.TraceError(@"OwnChanges: Beobachter warf " + ex.GetType().Name + ": " + ex.Message); }
            }
        }

        /// <summary>
        /// Für <see cref="JobQueue.Changed"/>: ist der Auftrag fertig, meldet es seine <see cref="Job.PathChanges"/> – je Auftrag genau
        /// einmal, auch wenn die Warteschlange den fertigen Auftrag mehrmals meldet. Von jedem Thread.
        /// </summary>
        public void ReportFinished(Job job)
        {
            if (!job.IsFinished) return;
            lock (_lock)
            {
                if (!_reported.Add(job.Id)) return;
            }
            Report(job.PathChanges);
        }
    }
}
