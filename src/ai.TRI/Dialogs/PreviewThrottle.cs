using System;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Gedrosselte Neuberechnung einer Vorschau (Mehrfach-Umbenennen): <see cref="Schedule"/> meldet eine geänderte Eingabe; gerechnet wird
    /// nach der Wartezeit auf dem Thread-Pool, mehrere Änderungen innerhalb der Wartezeit zählen einmal (die allererste Rechnung läuft ohne
    /// Wartezeit). Ein veraltetes Ergebnis – die Eingabe hat sich während der Rechnung wieder geändert – überschreibt nie ein neueres: es wird
    /// verworfen und neu gerechnet. Alles außer der Rechnung selbst läuft auf dem UI-Thread.
    /// </summary>
    /// <typeparam name="T">Das Ergebnis einer Rechnung.</typeparam>
    internal sealed class PreviewThrottle<T>
    {
        readonly TimeSpan _delay;
        readonly Func<bool> _isClosed;
        readonly CancellationToken _closed;
        readonly Func<Func<T>?> _snapshot;
        readonly Action<T> _apply;
        readonly Action _invalid;
        readonly Action<Exception> _failed;
        int _gen, _applied;
        bool _running;

        /// <param name="delay">Wartezeit nach einer Änderung.</param>
        /// <param name="isClosed">Ist der Dialog zu? Dann wird nichts mehr gerechnet oder übernommen.</param>
        /// <param name="closed">Bricht Warten und Rechnen ab, wenn der Dialog schließt.</param>
        /// <param name="snapshot">Liest die Eingabe (UI-Thread) und liefert die Rechnung dafür (läuft auf dem Thread-Pool) – oder null, wenn
        /// die Eingabe inzwischen ungültig ist; dann wird nicht gerechnet und <paramref name="invalid"/> gerufen.</param>
        /// <param name="apply">Übernimmt ein Ergebnis, das zur aktuellen Eingabe passt (UI-Thread); <see cref="Current"/> ist dann schon true.</param>
        /// <param name="invalid">Die Eingabe wurde während des Wartens ungültig.</param>
        /// <param name="failed">Die Rechnung warf eine Ausnahme (UI-Thread); die Schleife endet.</param>
        public PreviewThrottle(TimeSpan delay, Func<bool> isClosed, CancellationToken closed, Func<Func<T>?> snapshot, Action<T> apply,
            Action invalid, Action<Exception> failed)
        {
            _delay = delay;
            _isClosed = isClosed;
            _closed = closed;
            _snapshot = snapshot;
            _apply = apply;
            _invalid = invalid;
            _failed = failed;
        }

        /// <summary>Das zuletzt übernommene Ergebnis gehört zur aktuellen Eingabe (nichts mehr in Arbeit).</summary>
        public bool Current => _applied == _gen;

        /// <summary>Die Eingabe hat sich geändert, ist aber ungültig: das letzte Ergebnis gilt nicht mehr, gerechnet wird nicht.</summary>
        public void Invalidate() => _gen++;

        /// <summary>Die Eingabe hat sich geändert: neu rechnen lassen (gedrosselt).</summary>
        public void Schedule()
        {
            _gen++;
            if (_running || _isClosed()) return;
            _running = true;
            _ = LoopAsync(first: _applied == 0 && _gen == 1);
        }

        async Task LoopAsync(bool first)
        {
            try
            {
                while (!_isClosed() && _applied != _gen)
                {
                    if (!first) await Task.Delay(_delay, _closed);
                    first = false;
                    int gen = _gen;
                    Func<T>? compute = _snapshot();
                    if (compute == null)   // die Eingabe wurde ungültig, während gewartet wurde
                    {
                        _invalid();
                        return;
                    }
                    T result = await Task.Run(compute, _closed);
                    if (gen != _gen || _isClosed()) continue;   // ein veraltetes Ergebnis wird verworfen, die Schleife rechnet neu
                    _applied = gen;
                    _apply(result);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: die Vorschau darf den Dialog nie mitreißen; der Aufrufer zeigt die Meldung
                _failed(ex);
            }
            finally
            {
                _running = false;
            }
        }
    }
}
