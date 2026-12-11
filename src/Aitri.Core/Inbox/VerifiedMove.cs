using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Sicheres Verschieben einer Datei an einen festen Zielnamen (Konzept 5.3) – für den Belegeingang (Eingang → Transfer, Fehler,
    /// Originale; Transfer → Archiv). Nie ersetzt, nie still gelöscht:
    /// <list type="bullet">
    /// <item>Selbes Laufwerk: Umbenennen ohne Ersetzen (<c>replace: false</c>), bestmöglich dauerhaft (<c>durable</c>). Ein belegtes Ziel →
    /// <see cref="FsException"/> mit <see cref="FsError.AlreadyExists"/>, nichts verändert.</item>
    /// <item>Über Laufwerke: in eine eigene Teildatei neben dem Ziel kopieren (<see cref="FileCopier.PartPath"/> mit der Kennung des Auftrags;
    /// eine fremde Teildatei wird nie überschrieben, dann die nächste Nummer), bis auf den Datenträger schreiben, SHA-256 der Quelle (beim Lesen)
    /// und der Teildatei (neu gelesen) vergleichen, Zeiten übernehmen, ohne Ersetzen auf den Zielnamen umbenennen – erst dann die Quelle löschen.
    /// Abbruch oder Abweichung: die Teildatei ist weg, die Quelle unverändert.</item>
    /// <item>Scheitert danach das Löschen der Quelle, heißt das nicht, dass sie noch da ist (SMB meldet mitunter einen Fehler, obwohl gelöscht
    /// wurde; „nicht gefunden“: schon weg). Die Quelle wird neu angesehen: weg → verschoben (die Kopie ist das einzige Exemplar und bleibt);
    /// noch da → die eben angelegte Kopie wieder entfernen, der Fehler des Löschens geht weiter; nicht zu klären → beide bleiben
    /// (<see cref="BothCopiesKeptException"/>) – lieber doppelt als verloren.</item>
    /// </list>
    /// Greift auf das Dateisystem zu – nie auf dem UI-Thread.
    /// </summary>
    public static class VerifiedMove
    {
        /// <summary>So viele Teildatei-Namen je Ziel werden versucht, wenn fremde die vorigen belegen.</summary>
        const int MaxPartNames = 1000;

        /// <summary>
        /// Verschiebt <paramref name="from"/> nach <paramref name="to"/> (voller Zielpfad; der Ordner muss existieren). <paramref name="jobId"/>:
        /// Kennung im Namen der Teildatei (<see cref="FileCopier.PartPath"/>). Fehler: <see cref="FsException"/> (die Quelle ist dann unverändert,
        /// außer bei <see cref="BothCopiesKeptException"/>); Abbruch: <see cref="OperationCanceledException"/>.
        /// </summary>
        public static async Task MoveAsync(IFileSystem fs, string from, string to, Guid jobId, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentException.ThrowIfNullOrEmpty(from);
            ArgumentException.ThrowIfNullOrEmpty(to);
            ct.ThrowIfCancellationRequested();
            string dir = FsPath.Parent(to) ?? throw new FsException(FsError.InvalidName, to, L.T("Pfad ist zu kurz"));
            if (fs.SameVolume(from, dir))
            {
                fs.Rename(from, to, replace: false, durable: true);
                return;
            }
            await CopyVerifiedAsync(fs, from, to, dir, jobId, ct).ConfigureAwait(false);
            DeleteSource(fs, from, to);
        }

        /// <summary>SHA-256 (Hex, klein) des Inhalts einer Datei.</summary>
        internal static async Task<string> ShaAsync(IFileSystem fs, string path, CancellationToken ct)
        {
            using Stream s = fs.OpenRead(path);
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(s, ct).ConfigureAwait(false));
        }

        /// <summary>Kopie in die eigene Teildatei, geprüft, mit den Zeiten der Quelle, ohne Ersetzen auf <paramref name="to"/> umbenannt.</summary>
        static async Task CopyVerifiedAsync(IFileSystem fs, string from, string to, string dir, Guid jobId, CancellationToken ct)
        {
            string name = FsPath.Name(to);
            FileEntry src = fs.Stat(from) ?? throw new FsException(FsError.NotFound, from, L.T("Nicht (mehr) vorhanden"));
            string part = "";
            for (int n = 1; n <= MaxPartNames && part.Length == 0; n++)
            {
                string p = FileCopier.PartPath(dir, name, jobId, n);
                if (fs.Stat(p) == null) part = p;
            }
            if (part.Length == 0) throw new FsException(FsError.AlreadyExists, to, L.T("Am Ziel existiert bereits ein Element mit diesem Namen"));

            bool created = false, renamed = false;
            try
            {
                string srcSha;
                using (Stream input = fs.OpenRead(from))
                using (Stream output = fs.Create(part, overwrite: false))
                {
                    created = true;
                    srcSha = await CopyHashAsync(input, output, ct).ConfigureAwait(false);
                    if (output is FileStream f) f.Flush(true);
                    else output.Flush();
                }
                if (!string.Equals(await ShaAsync(fs, part, ct).ConfigureAwait(false), srcSha, StringComparison.Ordinal))
                    throw new FsException(FsError.Other, to, L.T("Die Kopie stimmt nicht mit dem Original überein."));
                fs.SetMetadata(part, src.ModifiedUtc, src.CreatedUtc, null);
                fs.Rename(part, to, replace: false, durable: true);
                renamed = true;
            }
            finally
            {
                if (created && !renamed) DeleteOwn(fs, part);
            }
        }

        /// <summary>Löscht die Quelle nach der geprüften Kopie; die Kopie wird nur entfernt, wenn die Quelle nachweislich noch da ist.</summary>
        static void DeleteSource(IFileSystem fs, string from, string to)
        {
            try
            {
                fs.DeleteFile(from);
            }
            catch (FsException e)
            {
                FileEntry? still;
                try
                {
                    still = fs.Stat(from);
                }
                catch (FsException check)
                {
                    throw new BothCopiesKeptException(e.Error, from,
                        L.F("Die Quelle ließ sich nicht löschen ({0}) und nicht prüfen ({1}); die geprüfte Kopie liegt in {2}.", e.Message, check.Message, to), to);
                }
                if (still == null) return;   // die Quelle ist weg: verschoben
                DeleteOwn(fs, to);           // die Quelle ist noch da: die eben angelegte Kopie wieder weg, sonst läge die Datei doppelt da
                throw;
            }
        }

        static async Task<string> CopyHashAsync(Stream input, Stream output, CancellationToken ct)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[FileCopier.BufferSize];
            int n;
            while ((n = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, n);
                await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }

        /// <summary>Löscht eine Datei, die dieser Vorgang selbst angelegt hat; scheitert es, bleibt sie (unschädlich: eine geprüfte Kopie bzw. Teildatei).</summary>
        static void DeleteOwn(IFileSystem fs, string path)
        {
            try { fs.DeleteFile(path); }
            catch (FsException e) { System.Diagnostics.Trace.TraceWarning(@"VerifiedMove: eigene Datei nicht gelöscht: " + e.Error); }
        }
    }

    /// <summary>
    /// Über Laufwerke verschoben, aber nicht zu Ende: die geprüfte Kopie liegt am Ziel (<see cref="Copy"/>), das Löschen der Quelle scheiterte
    /// und ob sie noch da ist, ließ sich nicht prüfen – beide Exemplare bleiben. <see cref="FsException.Error"/>: der Fehler beim Löschen;
    /// <see cref="Exception.Message"/> (übersetzt) nennt beide Gründe und den Ort der Kopie.
    /// </summary>
    public sealed class BothCopiesKeptException(FsError error, string path, string message, string copy) : FsException(error, path, message)
    {
        /// <summary>Die geprüfte Kopie am Ziel.</summary>
        public string Copy { get; } = copy;
    }
}
