using System;
using System.Collections.Generic;
using System.Threading;

namespace ToxArchiv
{
    public enum QueueState { Waiting, WaitingForOther, Running }

    /// <summary>Ein Eintrag der Warteschlange. State wird von der Warteschlange gesetzt; Lesen ist von jedem Thread aus erlaubt.</summary>
    public sealed class QueueItem
    {
        public string JobId, TargetId, JobName, TargetName;
        public RunKind Kind;
        volatile QueueState state;
        public QueueState State { get { return state; } internal set { state = value; } }
        internal BackupJob Job;
        internal BackupTarget Target;
    }

    /// <summary>
    /// Führt Sicherungsläufe nacheinander auf einem eigenen Hintergrund-Thread aus (ein Lauf je Windows-Benutzer, siehe RunLock).
    /// Vor jedem Lauf wartet sie, solange ein anderer Prozess (z. B. --cli job) die Sperre hält (Zustand WaitingForOther), hält die
    /// Sperre dann selbst über Lauf, Protokolle und Verlauf und gibt sie danach frei.
    /// Threads: Enqueue, Remove, CancelCurrent, Items usw. dürfen von jedem Thread aus aufgerufen werden. Die Ereignisse
    /// Changed und Finished kommen vom Hintergrund-Thread (nie unter der internen Sperre) – Abonnenten der Oberfläche müssen
    /// selbst auf den UI-Thread wechseln (Control.BeginInvoke).
    /// </summary>
    public sealed class BackupQueue
    {
        /// <summary>Abstand, in dem auf eine fremde Sperre gewartet wird (Millisekunden). Nur für Tests änderbar.</summary>
        internal static int PollMs = 1500;

        readonly object gate = new object();
        readonly List<QueueItem> items = new List<QueueItem>();   // wartende und der aktuelle Eintrag, in Reihenfolge
        QueueItem current;
        Progress progress;
        bool cancelled, worker;

        /// <summary>Ein Eintrag hat sich geändert (neu, Zustand, entfernt). Vom Hintergrund-Thread bzw. vom Aufrufer von Enqueue/Remove.</summary>
        public event Action Changed;
        /// <summary>Ein Eintrag ist fertig (auch abgebrochen oder gescheitert); der Bericht ist nie null. Vom Hintergrund-Thread.</summary>
        public event Action<QueueItem, RunReport> Finished;

        /// <summary>Momentaufnahme: wartende Einträge und der aktuelle (zuerst).</summary>
        public IReadOnlyList<QueueItem> Items { get { lock (gate) return items.ToArray(); } }
        /// <summary>Der Eintrag, der gerade läuft oder auf die Sperre wartet; sonst null.</summary>
        public QueueItem Current { get { lock (gate) return current; } }
        /// <summary>Fortschritt des aktuellen Laufs (für die Anzeige); null, wenn keiner läuft.</summary>
        public Progress Progress { get { lock (gate) return progress; } }
        public bool Busy { get { lock (gate) return current != null || items.Count > 0; } }

        /// <summary>Reiht einen Lauf ein; target = null: alle Ziele des Auftrags nacheinander. Derselbe Auftrag + Ziel + Art, der
        /// schon wartet oder läuft, wird ignoriert.</summary>
        public void Enqueue(BackupJob job, BackupTarget target, RunKind kind)
        {
            if (job == null) throw new ArgumentNullException("job");
            var targets = target != null ? new List<BackupTarget> { target } : new List<BackupTarget>(job.Targets);
            bool added = false;
            lock (gate)
            {
                foreach (var t in targets)
                {
                    if (items.Exists(i => i.JobId == job.Id && i.TargetId == t.Id && i.Kind == kind)) continue;
                    items.Add(new QueueItem
                    {
                        JobId = job.Id, TargetId = t.Id, JobName = job.Name, TargetName = t.Name, Kind = kind,
                        State = QueueState.Waiting, Job = job, Target = t,
                    });
                    added = true;
                }
                if (added && !worker)
                {
                    worker = true;
                    var th = new Thread(Work) { IsBackground = true, Name = "BackupQueue" };
                    th.Start();
                }
            }
            if (added) RaiseChanged();
        }

        /// <summary>Entfernt einen wartenden Eintrag; der laufende (oder auf die Sperre wartende) bleibt – dafür CancelCurrent.</summary>
        public bool Remove(QueueItem item)
        {
            bool ok;
            lock (gate)
            {
                ok = item != null && item != current && item.State == QueueState.Waiting && items.Remove(item);
            }
            if (ok) RaiseChanged();
            return ok;
        }

        /// <summary>Bricht den aktuellen Lauf ab (oder das Warten auf die Sperre); der nächste Eintrag beginnt danach.</summary>
        public void CancelCurrent()
        {
            lock (gate)
            {
                if (current == null) return;
                cancelled = true;
                if (progress != null) progress.Cancel = true;
                Monitor.PulseAll(gate);
            }
        }

        void RaiseChanged()
        {
            var h = Changed;
            if (h == null) return;
            try { h(); } catch (Exception) { }   // ein fehlerhafter Abonnent darf die Warteschlange nicht beenden
        }

        void RaiseFinished(QueueItem it, RunReport rep)
        {
            var h = Finished;
            if (h == null) return;
            try { h(it, rep); } catch (Exception) { }
        }

        void SetState(QueueItem it, QueueState s)
        {
            bool changed;
            lock (gate) { changed = it.State != s; it.State = s; }
            if (changed) RaiseChanged();
        }

        void Work()
        {
            while (true)
            {
                QueueItem it;
                lock (gate)
                {
                    if (items.Count == 0) { worker = false; return; }
                    it = items[0];
                    current = it;
                    progress = new Progress();
                    cancelled = false;
                }
                RaiseChanged();
                RunReport rep;
                try { rep = Process(it); }
                catch (Exception ex) { rep = Failed(it, ex.Message); }
                lock (gate)
                {
                    items.Remove(it);
                    current = null;
                    progress = null;
                    cancelled = false;
                }
                RaiseChanged();
                RaiseFinished(it, rep);
            }
        }

        static RunReport Failed(QueueItem it, string msg)
        {
            var now = DateTime.Now;
            var rep = new RunReport
            {
                JobId = it.JobId, JobName = it.JobName, TargetId = it.TargetId, TargetName = it.TargetName,
                Start = now, End = now, Full = it.Kind == RunKind.Full, DryRun = it.Kind == RunKind.DryRun,
                Result = RunResult.Failed,
            };
            rep.Errors.Add(msg);
            return rep;
        }

        RunReport Process(QueueItem it)
        {
            Progress p;
            IDisposable held = null;
            try
            {
                // 1. Warten, bis kein anderer Prozess läuft; dann die Sperre selbst nehmen
                while (true)
                {
                    lock (gate) { if (cancelled) return Failed(it, L.T("Abgebrochen.")); p = progress; }
                    if (!RunLock.IsHeld())
                    {
                        held = RunLock.TryAcquire();
                        if (held != null) break;   // null: ein anderer war schneller – wieder warten, nicht „läuft bereits“
                    }
                    SetState(it, QueueState.WaitingForOther);
                    lock (gate) { if (!cancelled) Monitor.Wait(gate, PollMs); }
                }
                SetState(it, QueueState.Running);

                // 2. Lauf, Protokolle und Verlauf unter derselben Sperre
                var o = new RunOptions { Full = it.Kind == RunKind.Full, DryRun = it.Kind == RunKind.DryRun };
                var rep = BackupRunner.Run(it.Job, it.Target, o, p, held);
                string local = null;
                try { local = BackupLog.WriteLocal(rep); } catch (Exception) { }
                try { BackupLog.WriteTarget(rep, it.Target); } catch (Exception) { }
                try { RunHistory.Append(it.JobId, it.TargetId, it.Kind, rep, local); } catch (Exception) { }
                return rep;
            }
            finally { if (held != null) held.Dispose(); }
        }
    }
}
