using System;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Arbeit, die an einem hängenden Dateisystem (getrenntes Netzlaufwerk) stecken bleiben kann, läuft auf einem eigenen Hintergrund-Thread statt
    /// auf einem des Pools: bleibt sie hängen, blockiert sie keinen Thread des Pools, und wer wartet, kann sie per Wächter aufgeben
    /// (Review Focus 2 von Stand 4: Suche ohne Index, Vergleich).
    /// </summary>
    internal static class OwnThread
    {
        /// <summary>Startet <paramref name="work"/> auf einem eigenen Hintergrund-Thread; Abbruch wird zur abgebrochenen Aufgabe.</summary>
        public static Task<T> Run<T>(Func<T> work, string name)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var t = new Thread(() =>
            {
                try { tcs.TrySetResult(work()); }
                catch (OperationCanceledException e) { tcs.TrySetCanceled(e.CancellationToken); }
                catch (Exception e) { tcs.TrySetException(e); }
            })
            { IsBackground = true, Name = name };
            t.Start();
            return tcs.Task;
        }

        /// <summary>Eine aufgegebene Aufgabe: ihr späterer Fehler gilt als beobachtet (kein UnobservedTaskException).</summary>
        public static void Observe(Task t)
            => t.ContinueWith(static x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }
}
