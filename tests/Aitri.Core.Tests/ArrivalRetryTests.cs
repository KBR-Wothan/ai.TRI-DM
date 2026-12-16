using System;
using System.Collections.Generic;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Wiederholung und Entprellung beim Anstecken (<see cref="ArrivalRetry"/>, U18; Review-Schwerpunkt 2): dasselbe Laufwerk löst in 2 min nur
    /// einmal aus; ein Ziel, dessen Lauf die Sperre belegt fand, ist alle 60 s wieder dran, solange das Laufwerk da ist, und kommt nach 30 min
    /// einmal zur Meldung; ein abgezogenes Laufwerk beendet still. Nur mit <see cref="FakeClock"/> – es wird nie echt gewartet.
    /// </summary>
    public class ArrivalRetryTests
    {
        readonly FakeClock _clock = new(new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc));
        readonly ArrivalRetry _retry;
        readonly ArrivalHit _hit = new(Guid.NewGuid(), "Sicherung", "t1", @"E:\");

        public ArrivalRetryTests() => _retry = new ArrivalRetry(_clock);

        static bool Present(string _) => true;

        [Fact]
        public void ArrivalRetry_Debounce_SameRootOnceIn2Min()
        {
            Assert.True(_retry.Accept(@"E:\"));
            // zweimal angesteckt (oder Windows meldet doppelt): innerhalb von 2 min nur einmal – auch ohne Trennzeichen, andere Schreibung
            _clock.Advance(TimeSpan.FromSeconds(5));
            Assert.False(_retry.Accept(@"E:\"));
            _clock.Advance(TimeSpan.FromSeconds(100));
            Assert.False(_retry.Accept(@"e:"));
            // ein anderes Laufwerk zählt für sich
            Assert.True(_retry.Accept(@"F:\"));
            // nach 2 min wieder
            _clock.Advance(ArrivalRetry.Debounce - TimeSpan.FromSeconds(105));
            Assert.True(_retry.Accept(@"E:\"));
            Assert.False(_retry.Accept(@"E:\"));
        }

        [Fact]
        public void ArrivalRetry_BusyThenFree_RunsOnce()
        {
            Assert.Empty(_retry.Due(Present));
            _retry.Busy(_hit);
            // vor Ablauf der Minute nicht
            _clock.Advance(ArrivalRetry.Every - TimeSpan.FromSeconds(1));
            Assert.Empty(_retry.Due(Present));
            _clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal([_hit], _retry.Due(Present));
            // jetzt frei: der Lauf ging (kein Busy) – nie wieder fällig, nichts zu melden
            for (int i = 0; i < 40; i++)
            {
                _clock.Advance(ArrivalRetry.Every);
                Assert.Empty(_retry.Due(Present));
                Assert.Empty(_retry.Expired());
            }
        }

        [Fact]
        public void ArrivalRetry_BusyAgain_KeepsTrying_UpdatesName()
        {
            _retry.Busy(_hit);
            _clock.Advance(ArrivalRetry.Every);
            Assert.Equal([_hit], _retry.Due(Present));
            // noch einmal belegt (Job inzwischen umbenannt): in einer Minute wieder, mit dem neuen Namen
            ArrivalHit renamed = _hit with { JobName = "Neu" };
            _retry.Busy(renamed);
            Assert.Empty(_retry.Due(Present));
            _clock.Advance(ArrivalRetry.Every);
            Assert.Equal([renamed], _retry.Due(Present));
        }

        [Fact]
        public void ArrivalRetry_DriveGone_StopsSilently()
        {
            _retry.Busy(_hit);
            bool present = true;
            var asked = new List<string>();
            Func<string, bool> probe = r =>
            {
                asked.Add(r);
                return present;
            };
            _clock.Advance(ArrivalRetry.Every);
            Assert.Equal([_hit], _retry.Due(probe));
            _retry.Busy(_hit);
            // abgezogen: nicht fällig, vergessen, keine Meldung – auch nach 30 min nicht
            present = false;
            _clock.Advance(ArrivalRetry.Every);
            Assert.Empty(_retry.Due(probe));
            Assert.Contains(@"E:\", asked);
            present = true;
            _clock.Advance(ArrivalRetry.GiveUp);
            Assert.Empty(_retry.Due(probe));
            Assert.Empty(_retry.Expired());
        }

        [Fact]
        public void ArrivalRetry_30Min_Expired()
        {
            _retry.Busy(_hit);
            int runs = 0;
            // jede Minute wieder versucht, jedes Mal belegt
            while (true)
            {
                _clock.Advance(ArrivalRetry.Every);
                IReadOnlyList<ArrivalHit> due = _retry.Due(Present);
                if (due.Count == 0) break;
                Assert.Empty(_retry.Expired());
                Assert.Equal([_hit], due);
                runs++;
                _retry.Busy(_hit);
            }
            // 29 Versuche nach dem ersten (Minute 1 … 29), dann ist die Frist um: genau einmal zur Meldung, danach vergessen
            Assert.Equal(29, runs);
            Assert.Equal([_hit], _retry.Expired());
            Assert.Empty(_retry.Expired());
            _clock.Advance(ArrivalRetry.Every);
            Assert.Empty(_retry.Due(Present));
            Assert.Empty(_retry.Expired());
        }
    }
}
