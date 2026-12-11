using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>Eine abgewiesene Datei im Fehlerordner: voller Pfad und der Grund aus ihrer Begründung (leer, wenn es keine gibt).</summary>
    public sealed record ErrorFile(string Path, string Reason);

    /// <summary>
    /// Der Bereich „Fehler“ des Belegeingangs (Konzept 5.2, 5.8): die abgewiesenen Dateien im Fehlerordner (und im bisherigen, solange er
    /// vermerkt ist) mit dem Grund aus der Begründung &lt;Name&gt;.txt, die die Eingangsprüfung daneben schreibt; „Erneut versuchen“ legt eine Datei
    /// in den Eingang zurück. Liest und schreibt das Dateisystem – nie auf dem UI-Thread.
    /// </summary>
    public static class InboxErrors
    {
        const string ReasonSuffix = @".txt";
        /// <summary>So viel einer Begründung wird höchstens gelesen.</summary>
        const int MaxReasonBytes = 8 * 1024;
        const int MaxNames = 10000;

        /// <summary>
        /// Die Dateien im Fehlerordner des Jobs und im vermerkten bisherigen (<see cref="LegacyDirs.Error"/>), nach Namen sortiert; ohne die
        /// Begründungen (auch verwaiste, <see cref="IsReason"/>), ohne Ordner und Teildateien. Ein Ordner, den es (noch) nicht gibt,
        /// ist leer. Lässt sich einer nicht lesen: <see cref="FsException"/>.
        /// </summary>
        public static IReadOnlyList<ErrorFile> List(IFileSystem fs, InboxJob job)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentNullException.ThrowIfNull(job);
            var dirs = new List<string> { job.ErrorPath() };
            if (job.Legacy?.Error is { Length: > 0 } old && !fs.NameComparer.Equals(FsPath.Normalize(old), FsPath.Normalize(dirs[0]))) dirs.Add(old);
            var result = new List<ErrorFile>();
            foreach (string dir in dirs)
            {
                if (fs.Stat(dir) is not { IsDir: true }) continue;
                List<FileEntry> entries = fs.Enumerate(dir, CancellationToken.None).Where(e => !e.IsDir && !InboxIntake.IsHelperName(e.Name)).ToList();
                var names = new HashSet<string>(entries.Select(e => e.Name), fs.NameComparer);
                foreach (FileEntry e in entries.OrderBy(e => e.Name, fs.NameComparer))
                {
                    if (IsReason(e.Name, names)) continue;
                    string path = FsPath.Combine(dir, e.Name);
                    string reason = names.Contains(e.Name + ReasonSuffix) ? ReadReason(fs, path + ReasonSuffix) : "";
                    result.Add(new ErrorFile(path, reason));
                }
            }
            return result;
        }

        /// <summary>
        /// Eine Begründung „&lt;Name&gt;.txt“ der Eingangsprüfung, keine abgewiesene Datei: die Datei &lt;Name&gt; liegt daneben – oder sie fehlt (die Datei
        /// wurde von Hand weggenommen), &lt;Name&gt; hat selbst eine Endung („x.pdf.txt“) und es gibt keine Begründung zu dieser „.txt“ (eine
        /// abgewiesene „.txt“ hätte eine). So erscheint eine verwaiste Begründung nie als abgewiesene Datei und kommt nie in den Eingang.
        /// </summary>
        static bool IsReason(string name, HashSet<string> names)
        {
            if (!name.EndsWith(ReasonSuffix, StringComparison.OrdinalIgnoreCase)) return false;
            string stem = name[..^ReasonSuffix.Length];
            return names.Contains(stem) || (Path.HasExtension(stem) && !names.Contains(name + ReasonSuffix));
        }

        /// <summary>
        /// Der Grund aus einer Begründung: ihre erste Zeile ohne „Grund: “ (in der Sprache, in der sie geschrieben wurde, steht es womöglich
        /// anders – dann die ganze Zeile). Nicht lesbar: "".
        /// </summary>
        static string ReadReason(IFileSystem fs, string path)
        {
            try
            {
                using Stream s = fs.OpenRead(path);
                var buffer = new byte[MaxReasonBytes];
                int n = 0, read;
                while (n < buffer.Length && (read = s.Read(buffer, n, buffer.Length - n)) > 0) n += read;
                string text = new StreamReader(new MemoryStream(buffer, 0, n), Encoding.UTF8, detectEncodingFromByteOrderMarks: true).ReadToEnd();
                string first = text.Split('\n')[0].Trim();
                string prefix = L.F("Grund: {0}", "");
                return first.StartsWith(prefix, StringComparison.Ordinal) ? first[prefix.Length..].Trim() : first;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "";
            }
        }

        /// <summary>
        /// Steht der Inhalt dieser Datei in Verarbeitet.json des Jobs (Grund „bereits verarbeitet“ – ein Versuch würde sie wieder abweisen)? Dann
        /// seine SHA-256, sonst null. Liest die ganze Datei.
        /// </summary>
        public static async Task<string?> ProcessedShaAsync(IFileSystem fs, string jobDir, string path, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(fs);
            string sha = await VerifiedMove.ShaAsync(fs, path, ct).ConfigureAwait(false);
            return new ProcessedList(jobDir).Find(sha) != null ? sha : null;
        }

        /// <summary>
        /// „Erneut versuchen“: legt die Datei in den Eingang zurück – unter dem ersten freien Namen („Name (2).pdf“ …), nie ersetzt, über
        /// <see cref="VerifiedMove"/> (auch über Laufwerke) – und löscht danach ihre Begründung. Mit <paramref name="forgetSha"/> (nur nach
        /// Rückfrage, Grund „bereits verarbeitet“) wird vorher der Vermerk in Verarbeitet.json entfernt, sonst wiese der nächste Lauf sie wieder
        /// ab; wird die Datei dann nicht zurückgelegt (Fehler, Abbruch), kommt der Vermerk wieder. Gibt den neuen Pfad im Eingang zurück. Fehler:
        /// <see cref="FsException"/> (die Datei bleibt im Fehlerordner) bzw. IOException.
        /// </summary>
        public static async Task<string> RetryAsync(IFileSystem fs, InboxJob job, string jobDir, string path, string? forgetSha, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentNullException.ThrowIfNull(job);
            ArgumentException.ThrowIfNullOrEmpty(path);
            var processed = new ProcessedList(jobDir);
            ProcessedRecord? forgotten = forgetSha != null ? processed.Find(forgetSha) : null;
            if (forgotten != null) processed.Remove(forgotten.Sha);
            try
            {
                return await MoveBackAsync(fs, job.InputDir, path, ct).ConfigureAwait(false);
            }
            catch
            {
                // nicht zurückgelegt (Fehler, Abbruch): der Duplikatschutz kommt wieder – die Datei liegt ja noch im Fehlerordner
                if (forgotten != null) processed.Upsert(forgotten);
                throw;
            }
        }

        /// <summary>In den Eingang unter dem ersten freien Namen (entsteht er inzwischen, der nächste), dann die Begründung löschen.</summary>
        static async Task<string> MoveBackAsync(IFileSystem fs, string input, string path, CancellationToken ct)
        {
            string name = FsPath.Name(path);
            for (int i = 1; ; i++)
            {
                string to = FsPath.Combine(input, FreeName(fs, input, name));
                try
                {
                    await VerifiedMove.MoveAsync(fs, path, to, Guid.NewGuid(), ct).ConfigureAwait(false);
                    try { JobErrors.IfPresent(path + ReasonSuffix, () => fs.DeleteFile(path + ReasonSuffix)); }
                    catch (Exception e) when (JobErrors.Classify(e, path) != null)
                    {
                        // die Datei ist zurück im Eingang; die Begründung bleibt dann eben liegen
                        System.Diagnostics.Trace.TraceWarning(@"InboxErrors: Begründung nicht gelöscht: " + e.GetType().Name);
                    }
                    return to;
                }
                catch (FsException e) when (e.Error == FsError.AlreadyExists && i < 20) { }   // inzwischen belegt: der nächste freie Name
            }
        }

        /// <summary>Erster freier Name „Name.ext“, „Name (2).ext“ … im Ordner.</summary>
        static string FreeName(IFileSystem fs, string dir, string name)
        {
            string ext = Path.GetExtension(name);
            string stem = name[..^ext.Length];
            for (int n = 1; n <= MaxNames; n++)
            {
                string candidate = n == 1 ? name : stem + " (" + n.ToString(CultureInfo.InvariantCulture) + ")" + ext;
                if (fs.Stat(FsPath.Combine(dir, candidate)) == null) return candidate;
            }
            throw new FsException(FsError.AlreadyExists, FsPath.Combine(dir, name), L.T("Am Ziel existiert bereits ein Element mit diesem Namen"));
        }
    }
}
