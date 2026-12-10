using System;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Die KI-Anfrage eines Dialogs: höchstens eine zugleich, abbrechbar (Esc, Weitertippen, Schließen). Eine Antwort, die nach dem Abbruch –
    /// oder nach einer neueren Anfrage – ankommt, wird verworfen. UI-Thread.
    /// </summary>
    internal sealed class KiRequestRun
    {
        CancellationTokenSource? _run;

        /// <summary>Es wird gerade auf eine Antwort gewartet.</summary>
        public bool IsRunning => _run != null;

        /// <summary>
        /// Startet <paramref name="send"/> (eine laufende Anfrage wird abgebrochen). Liefert (true, Ergebnis), wenn die Anfrage beim Eintreffen
        /// noch gilt – sonst (false, default): abgebrochen oder abgelöst, das Ergebnis zählt nicht.
        /// </summary>
        public async Task<(bool Current, T Result)> RunAsync<T>(Func<CancellationToken, Task<T>> send)
        {
            Cancel();
            var run = new CancellationTokenSource();
            _run = run;
            try
            {
                T result = await send(run.Token);
                if (!ReferenceEquals(_run, run) || run.IsCancellationRequested) return (false, default!);
                return (true, result);
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested)
            {
                return (false, default!);
            }
            finally
            {
                if (ReferenceEquals(_run, run)) _run = null;
                run.Dispose();
            }
        }

        /// <summary>Bricht die laufende Anfrage ab; ihre Antwort wird verworfen.</summary>
        public void Cancel()
        {
            if (_run is not { } run) return;
            _run = null;
            run.Cancel();
        }
    }
}
