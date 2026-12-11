using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Documents.Tests
{
    /// <summary>Startet über einen anderen Launcher (in den Tests den echten) und merkt sich jeden Start mit allem, was in die Eingabe ging.</summary>
    sealed class RecordingLauncher(IProcessLauncher inner) : IProcessLauncher
    {
        /// <summary>Ein Start: Programm, Argumente, Grenzen, alles aus der Eingabe und die Nummer des Prozesses.</summary>
        public sealed record Start(string Program, IReadOnlyList<string> Arguments, ProcessLimits Limits, MemoryStream Input, int Id);

        readonly List<Start> _starts = [];

        public IReadOnlyList<Start> Starts
        {
            get { lock (_starts) return [.. _starts]; }
        }

        ILimitedProcess IProcessLauncher.Start(string program, IReadOnlyList<string> arguments, ProcessLimits limits)
        {
            ILimitedProcess p = inner.Start(program, arguments, limits);
            var input = new MemoryStream();
            lock (_starts) _starts.Add(new Start(program, [.. arguments], limits, input, p.Id));
            return new TeeProcess(p, input);
        }

        public string CreateWorkDir() => inner.CreateWorkDir();

        /// <summary>Reicht alles weiter; was in die Eingabe geschrieben wird, kommt zusätzlich in <paramref name="copy"/>.</summary>
        sealed class TeeProcess(ILimitedProcess inner, MemoryStream copy) : ILimitedProcess
        {
            Stream? _input;

            public int Id => inner.Id;
            public Stream Input => _input ??= new TeeStream(inner.Input, copy);
            public Stream Output => inner.Output;
            public bool MemoryLimitHit => inner.MemoryLimitHit;
            public bool TimeLimitHit => inner.TimeLimitHit;
            public Task<int> WaitForExitAsync(CancellationToken ct) => inner.WaitForExitAsync(ct);
            public void Kill() => inner.Kill();
            public void Dispose() => inner.Dispose();
        }

        sealed class TeeStream(Stream s, MemoryStream copy) : Stream
        {
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => s.Flush();
            public override Task FlushAsync(CancellationToken ct) => s.FlushAsync(ct);
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count)
            {
                lock (copy) copy.Write(buffer, offset, count);
                s.Write(buffer, offset, count);
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
            {
                lock (copy) copy.Write(buffer.Span);
                return s.WriteAsync(buffer, ct);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) s.Dispose();
                base.Dispose(disposing);
            }
        }
    }

    /// <summary>Verweise eigener Bibliotheken (aus den Metadaten der Dateien im Ausgabeordner, ohne sie zu laden).</summary>
    static class HelperReferences
    {
        /// <summary>
        /// Die eigenen Bibliotheken (Name beginnt mit „Aitri“/„aitri“), die <paramref name="start"/> direkt oder über andere eigene verweist,
        /// <paramref name="start"/> eingeschlossen.
        /// </summary>
        public static IReadOnlyCollection<string> OwnAssemblies(string dir, string start)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>([start]);
            while (queue.TryDequeue(out string? name))
            {
                if (!seen.Add(name)) continue;
                string file = Path.Combine(dir, name + ".dll");
                if (!File.Exists(file)) continue;
                using var pe = new PEReader(File.OpenRead(file));
                MetadataReader md = pe.GetMetadataReader();
                foreach (string r in md.AssemblyReferences.Select(h => md.GetString(md.GetAssemblyReference(h).Name)))
                    if (r.StartsWith("Aitri", StringComparison.OrdinalIgnoreCase)) queue.Enqueue(r);
            }
            return seen;
        }
    }
}
