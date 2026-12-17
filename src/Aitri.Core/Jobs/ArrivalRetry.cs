using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Ein Ziel, das beim Anstecken laufen soll (Spec 4.11): Job (Id und Name zum Zeitpunkt der Prüfung), Ziel-Id und die Wurzel des Laufwerks,
    /// auf dem sein Kennzeichen liegt.
    /// </summary>
    public sealed record ArrivalHit(Guid JobId, string JobName, string TargetId, string Root);

    /// <summary>
    /// Ein Ziel, dessen Kennzeichen auf dem angesteckten Laufwerk liegt, dessen gespeicherter Pfad aber auf einem anderen Laufwerk (U19): es wird
    /// nicht gesichert, sondern gemeldet. <see cref="NewPath"/>: wo es jetzt liegt.
    /// </summary>
    public sealed record ArrivalMoved(string JobName, string TargetName, string NewPath);

    /// <summary>
    /// Wiederholung und Entprellung beim Anstecken (U18). <see cref="Accept"/>: dasselbe Laufwerk löst innerhalb von <see cref="Debounce"/> nur
    /// einmal aus. War die Sperre je Benutzer belegt (<see cref="Busy"/>), ist das Ziel alle <see cref="Every"/> wieder fällig (<see cref="Due"/>),
    /// solange sein Laufwerk da ist – ein abgezogenes Laufwerk beendet das still. Wer <see cref="GiveUp"/> lang nicht laufen konnte, kommt einmal
    /// aus <see cref="Expired"/> (für die Meldung) und ist dann vergessen. Zeit nur über <see cref="IClock"/>. Threadsicher.
    /// </summary>
    public sealed class ArrivalRetry(IClock clock)
    {
        public static readonly TimeSpan Every = TimeSpan.FromSeconds(60), GiveUp = TimeSpan.FromMinutes(30), Debounce = TimeSpan.FromMinutes(2);

        /// <summary>Ein wartendes Ziel: seit wann es nicht laufen kann und wann es wieder dran ist.</summary>
        sealed class Waiting(ArrivalHit hit, DateTime first, DateTime next)
        {
            public ArrivalHit Hit = hit;
            public readonly DateTime First = first;
            public DateTime Next = next;
            /// <summary>Aus <see cref="Due"/> geholt und gerade im Lauf: zählt nicht als wartend, behält aber <see cref="First"/>.</summary>
            public bool Out;
        }

        readonly IClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        readonly object _sync = new();
        readonly Dictionary<string, DateTime> _accepted = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Waiting> _waiting = new(StringComparer.OrdinalIgnoreCase);

        static string Key(ArrivalHit h) => h.JobId.ToString(@"N") + "|" + h.TargetId + "|" + Norm(h.Root);

        static string Norm(string root) => root.TrimEnd('\\', '/');

        /// <summary>Löst das Anstecken von <paramref name="root"/> jetzt aus? Nein, wenn dasselbe Laufwerk vor weniger als <see cref="Debounce"/> auslöste.</summary>
        public bool Accept(string root)
        {
            ArgumentNullException.ThrowIfNull(root);
            DateTime now = _clock.UtcNow;
            string key = Norm(root);
            lock (_sync)
            {
                if (_accepted.TryGetValue(key, out DateTime last) && now - last < Debounce) return false;
                _accepted[key] = now;
                foreach (string old in _accepted.Where(kv => now - kv.Value >= Debounce).Select(kv => kv.Key).ToList()) if (old != key) _accepted.Remove(old);
                return true;
            }
        }

        /// <summary>
        /// Der Lauf des Ziels fand die Sperre je Benutzer belegt: in <see cref="Every"/> wieder fällig. War es schon wartend (oder kam es eben aus
        /// <see cref="Due"/>), zählt die Frist <see cref="GiveUp"/> weiter ab dem ersten Mal.
        /// </summary>
        public void Busy(ArrivalHit hit)
        {
            ArgumentNullException.ThrowIfNull(hit);
            DateTime now = _clock.UtcNow;
            lock (_sync)
            {
                Prune(now);
                if (_waiting.TryGetValue(Key(hit), out Waiting? w))
                {
                    w.Hit = hit;
                    w.Next = now + Every;
                    w.Out = false;
                }
                else _waiting[Key(hit)] = new Waiting(hit, now, now + Every);
            }
        }

        /// <summary>
        /// Die Ziele, die jetzt wieder dran sind (sie gelten dann als im Lauf; ist die Sperre wieder belegt, meldet der Aufrufer <see cref="Busy"/>).
        /// Ist das Laufwerk eines wartenden Ziels weg (<paramref name="rootPresent"/> falsch), wird es still vergessen. Ziele, deren Frist
        /// <see cref="GiveUp"/> um ist, kommen nicht hier, sondern aus <see cref="Expired"/>.
        /// </summary>
        public IReadOnlyList<ArrivalHit> Due(Func<string, bool> rootPresent)
        {
            ArgumentNullException.ThrowIfNull(rootPresent);
            DateTime now = _clock.UtcNow;
            List<Waiting> waiting;
            lock (_sync)
            {
                Prune(now);
                waiting = _waiting.Values.Where(w => !w.Out).ToList();
            }
            // rootPresent fragt das Dateisystem: nicht unter der Sperre
            var present = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (Waiting w in waiting)
            {
                string r = Norm(w.Hit.Root);
                if (!present.ContainsKey(r)) present[r] = rootPresent(w.Hit.Root);
            }
            var due = new List<ArrivalHit>();
            lock (_sync)
            {
                foreach (Waiting w in waiting)
                {
                    string key = Key(w.Hit);
                    if (!_waiting.TryGetValue(key, out Waiting? cur) || cur != w || w.Out) continue;
                    if (!present[Norm(w.Hit.Root)])
                    {
                        _waiting.Remove(key);   // abgezogen: still vorbei
                        continue;
                    }
                    if (now - w.First >= GiveUp || w.Next > now) continue;
                    w.Out = true;
                    due.Add(w.Hit);
                }
            }
            return due;
        }

        /// <summary>Die wartenden Ziele, die <see cref="GiveUp"/> lang nicht laufen konnten: einmal geliefert (für die Meldung), dann vergessen.</summary>
        public IReadOnlyList<ArrivalHit> Expired()
        {
            DateTime now = _clock.UtcNow;
            lock (_sync)
            {
                List<Waiting> gone = _waiting.Values.Where(w => !w.Out && now - w.First >= GiveUp).ToList();
                foreach (Waiting w in gone) _waiting.Remove(Key(w.Hit));
                return gone.Select(w => w.Hit).ToList();
            }
        }

        /// <summary>Ein Ziel aus <see cref="Due"/>, das nicht wieder <see cref="Busy"/> wurde, ist nach einem weiteren Takt vergessen.</summary>
        void Prune(DateTime now)
        {
            foreach (string k in _waiting.Where(kv => kv.Value.Out && now - kv.Value.Next >= Every).Select(kv => kv.Key).ToList()) _waiting.Remove(k);
        }
    }
}
