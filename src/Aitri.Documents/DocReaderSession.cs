using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Liest Text für den Index mit einem Leseprozess (<see cref="IsolatedDocumentReader.ProgramName"/>, abgeschottet, Speichergrenze
    /// <see cref="MemoryLimit"/>) für viele Dateien nacheinander (Protokoll v3) – der Start eines Prozesses je Datei wäre für den Index zu
    /// langsam. Der Prozess startet bei Bedarf und wird neu gestartet (der alte beendet) nach <see cref="IndexLimits.FilesPerProcess"/>
    /// Dateien, nach jeder Antwort ohne Text (Zustand weder <see cref="TextState.Indexed"/> noch <see cref="TextState.NoTextLayer"/>) und nach
    /// jeder Grenze. Grenzen je Datei: Zeit <see cref="TimeLimit"/> je Anfrage (danach wird der Prozess beendet: „dauert zu lange“), Speicher
    /// – den misst das System je Prozess; erreicht ihn ein Prozess, der schon Dateien gelesen hat, liest ein frischer die Datei noch einmal,
    /// erst dort heißt es <see cref="TextState.TooLarge"/> (F8). Ein Absturz oder eine unvollständige Antwort: <see cref="TextState.Unreadable"/>.
    /// Die Datei liest ai.TRI selbst über <paramref name="fs"/> (wie <see cref="IsolatedDocumentReader.Load"/>); fehlt sie, ist sie gesperrt
    /// oder zu groß, ist das ohne Leseprozess klar. Ein Abbruch über ct beendet den Prozess sofort. Lässt sich der Leseprozess nicht starten,
    /// kommt das als <see cref="FsException"/> (kein Fehler der Datei). Anfragen einer Sitzung laufen nacheinander; alle Datei- und
    /// Prozessaufrufe laufen im Hintergrund, nie auf dem aufrufenden (UI-)Thread. Plattformneutral: gestartet wird über
    /// <see cref="IProcessLauncher"/>, die Priorität bestimmt <see cref="LowPriority"/>.
    /// </summary>
    public sealed class DocReaderSession(IProcessLauncher launcher, IFileSystem fs, string program) : IIndexTextReader, IAsyncDisposable
    {
        readonly SemaphoreSlim _gate = new(1, 1);
        ILimitedProcess? _process;
        string? _work;
        int _served;
        bool _disposed;

        public long MemoryLimit { get; init; } = IsolatedDocumentReader.DefaultMemoryLimit;

        /// <summary>So lange darf das Lesen einer Datei dauern – je Datei, nicht je Prozess.</summary>
        public TimeSpan TimeLimit { get; init; } = IsolatedDocumentReader.DefaultTimeLimit;

        /// <summary>Leseprozesse mit niedrigerer Priorität (<see cref="ProcessLimits.LowPriority"/>), z. B. für den Index im Hintergrund.</summary>
        public bool LowPriority { get; init; }

        /// <summary>Testhaken: so viele Leseprozesse hat die Sitzung gestartet.</summary>
        internal int ProcessStarts { get; private set; }

        public Task<IndexText> ReadAsync(string path, CancellationToken ct)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // ohne Text für den Index: ohne Lesen, ohne Leseprozess
            if (!ContentTypes.IsIndexed(path)) return Task.FromResult(DocumentReader.NotIndexed(path));
            ct.ThrowIfCancellationRequested();
            // Datei- und Prozessaufrufe nie auf dem aufrufenden (UI-)Thread: ein Netzlaufwerk kann hängen
            return Task.Run(() => ReadCoreAsync(path, ct), ct);
        }

        async Task<IndexText> ReadCoreAsync(string path, CancellationToken ct)
        {
            byte[] content;
            try
            {
                content = IsolatedDocumentReader.Load(fs, path, IndexLimits.MaxChars, ct);
            }
            catch (DocumentReader.FileTooLargeException e)
            {
                return DocumentReader.Failed(TextState.TooLarge, e.Message);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return DocumentReader.Failed(TextState.Unreadable, e.Message);   // fehlt, gesperrt, keine Rechte – wie im Dateisystem
            }
            IReadOnlyList<ReadOnlyMemory<byte>> request = DocReaderProtocol.WriteRequest(new DocReaderProtocol.Request(content, FsPath.Name(path),
                IndexLimits.MaxPages, IndexLimits.MaxChars, false, L.Current, DocReaderProtocol.RequestKind.IndexText));
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return await ServeAsync(path, request, ct).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Schickt die Anfrage an den laufenden (oder einen neuen) Leseprozess und wertet die Antwort aus; startet neu, wo nötig.</summary>
        async Task<IndexText> ServeAsync(string path, IReadOnlyList<ReadOnlyMemory<byte>> request, CancellationToken ct)
        {
            bool retried = false;
            while (true)
            {
                ILimitedProcess process = Running(path);
                bool fresh = _served == 0;
                (IndexText? answer, bool timedOut) = await ExchangeAsync(process, request, ct).ConfigureAwait(false);
                if (answer != null && !timedOut && !ct.IsCancellationRequested)
                {
                    _served++;
                    if (answer.State is not (TextState.Indexed or TextState.NoTextLayer) || _served >= IndexLimits.FilesPerProcess)
                        await StopAsync().ConfigureAwait(false);
                    return answer;
                }
                // keine (verwertbare) Antwort, oder eine Grenze hat zugeschlagen: dieser Prozess ist am Ende
                bool memory = await StopAsync().ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (answer != null) return answer;   // vollständig, kurz bevor die Zeitgrenze kam
                if (memory)
                {
                    // die Grenze gilt je Prozess: auch Reste früherer Dateien zählen mit – ein frischer Prozess versucht es noch einmal
                    if (!fresh && !retried)
                    {
                        retried = true;
                        continue;
                    }
                    return DocumentReader.Failed(TextState.TooLarge, L.F("Das Lesen braucht zu viel Speicher (über {0}).",
                        Format.Size(MemoryLimit, CultureInfo.CurrentCulture)));
                }
                if (timedOut)
                    return DocumentReader.Failed(TextState.Unreadable, L.F("Das Lesen dauert zu lange (über {0} s).",
                        Math.Max(1, (int)Math.Round(TimeLimit.TotalSeconds))));
                Trace.TraceWarning(@"DocReaderSession: Leseprozess ohne gültige Antwort beendet");
                return DocumentReader.Failed(TextState.Unreadable, L.T("Die Datei lässt sich nicht lesen: zu groß, zu aufwendig oder beschädigt."));
            }
        }

        /// <summary>
        /// Der laufende Leseprozess oder ein neuer: abgeschottet, mit Speichergrenze, ohne Zeitgrenze im Launcher (die gilt je Anfrage), mit
        /// eigenem Arbeitsordner (TEMP), Priorität nach <see cref="LowPriority"/>.
        /// </summary>
        ILimitedProcess Running(string path)
        {
            if (_process != null) return _process;
            string work;
            try
            {
                work = launcher.CreateWorkDir();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw IsolatedDocumentReader.StartFailed(path, e);
            }
            try
            {
                _process = launcher.Start(program, [], new ProcessLimits(MemoryLimit, null, Sandboxed: true, WorkDir: work, LowPriority: LowPriority));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                WorkDirs.Delete(work);
                throw IsolatedDocumentReader.StartFailed(path, e);
            }
            _work = work;
            _served = 0;
            ProcessStarts++;
            return _process;
        }

        /// <summary>
        /// Schickt eine Anfrage und liest genau einen Rahmen als Antwort. Nach <see cref="TimeLimit"/> (ab dem Senden) oder bei einem Abbruch
        /// über <paramref name="ct"/> wird der Prozess beendet; damit enden auch Ein- und Ausgabe. Antwort null: keine (gültige).
        /// </summary>
        async Task<(IndexText? Answer, bool TimedOut)> ExchangeAsync(ILimitedProcess process, IReadOnlyList<ReadOnlyMemory<byte>> request,
            CancellationToken ct)
        {
            int timedOut = 0;
            IndexText? answer = null;
            using (var timer = new CancellationTokenSource(TimeLimit))
            using (timer.Token.Register(() =>
                   {
                       Volatile.Write(ref timedOut, 1);
                       process.Kill();
                   }))
            using (ct.Register(process.Kill))
            {
                try
                {
                    foreach (ReadOnlyMemory<byte> part in request) await process.Input.WriteAsync(part).ConfigureAwait(false);
                    await process.Input.FlushAsync().ConfigureAwait(false);
                }
                catch (IOException) { }   // schon beendet: die Ausgabe ist dann leer
                catch (ObjectDisposedException) { }
                try
                {
                    answer = DocReaderProtocol.ReadIndexAnswer(await DocReaderProtocol.ReadFrameAsync(process.Output, DocReaderProtocol.MaxIndexAnswerBytes)
                        .ConfigureAwait(false));
                }
                catch (InvalidDataException) { }   // unvollständig: Absturz, Grenze, Abbruch
            }
            // erst nach dem Abmelden gelesen: kommt die Zeitgrenze nicht mehr, steht hier ihr endgültiger Wert
            return (answer, Volatile.Read(ref timedOut) != 0);
        }

        /// <summary>
        /// Beendet den Leseprozess (falls einer läuft), wartet auf sein Ende und löscht seinen Arbeitsordner. Liefert, ob er die Speichergrenze
        /// erreicht hat.
        /// </summary>
        async Task<bool> StopAsync()
        {
            ILimitedProcess? process = _process;
            string? work = _work;
            _process = null;
            _work = null;
            _served = 0;
            if (process == null) return false;
            bool memory;
            using (process)
            {
                process.Kill();
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                memory = process.MemoryLimitHit;
            }
            if (work != null) WorkDirs.Delete(work);
            return memory;
        }

        /// <summary>Beendet den Leseprozess; eine laufende Anfrage wird vorher fertig (wer nicht warten will, bricht sie über ihr ct ab).</summary>
        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await Task.Run(StopAsync).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
