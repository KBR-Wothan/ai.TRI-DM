using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// „Text erkennen“ (Konzept 5.3): erkennt den Text von Scans ohne Textebene und legt ihn <b>nur</b> in den Ordner der erkannten Texte
    /// (<see cref="OcrStore"/>, je Prüfsumme eine Datei) – den Index ergänzt der Schreiber von dort, auch für umbenannte und verschobene Kopien.
    /// Die Datei des Nutzers wird nie geschrieben (<see cref="IPdfTools.RecognizePagesAsync"/>: auch signierte PDFs und E-Rechnungen, F14).
    /// Je Datei: SHA-256 über das Dateisystem; steht die Prüfsumme schon im Speicher, wird übersprungen (auch eine Kopie unter anderem Namen).
    /// Läuft als Auftrag der Warteschlange (Fortschritt, Anhalten, Abbruch), keine Rückgängig-Aktion. Wer die Dateien wählt (nur solche in einem
    /// Suchort, F13), entscheidet der Befehl <c>search.recognize</c>. Fehlen die Werkzeuge, endet der Auftrag, bevor etwas erkannt wird
    /// (<see cref="IPdfTools.Unavailable"/> wird hier im Hintergrund noch einmal gefragt, F15); eine Datei, die sich währenddessen ändert,
    /// wird nicht gemerkt (der Text gehörte sonst unter eine falsche Prüfsumme); kein erkannter Text wird als Vermerk (<see cref="OcrStore.WriteBlank"/>) festgehalten, nicht wiederholt (außer mit <c>retryBlank</c>) und nie als Text.
    /// </summary>
    public sealed class OcrIndexJob(IFileSystem fs, IPdfTools pdf, OcrStore store, IReadOnlyList<string> files, OcrOptions o, bool retryBlank = false) : Job
    {
        readonly string[] _files = files.ToArray();

        /// <summary>Die Dateien, in der Reihenfolge der Bearbeitung.</summary>
        public IReadOnlyList<string> Files => _files;

        /// <summary>Dateien, für die der Text schon im Speicher stand (nicht erneut erkannt).</summary>
        public int Skipped => Volatile.Read(ref _skipped);

        /// <summary>Dateien, deren Text dieser Auftrag neu gespeichert hat.</summary>
        public int Recognized => Volatile.Read(ref _recognized);

        /// <summary>„Erneut erkennen“: auch Scans, bei denen die Erkennung schon ohne Ergebnis lief (Vermerk <see cref="OcrStore.IsBlank"/>); der Vermerk bleibt, bis ein Ergebnis da ist.</summary>
        public bool RetryBlank => retryBlank;

        /// <summary>Dateien, bei denen die Erkennung keinen Text fand (leere Seiten); vermerkt, nicht wiederholt.</summary>
        public int Blank => Volatile.Read(ref _blank);

        int _skipped, _recognized, _blank;

        public override string Title => L.F("Text erkennen ({0} Dateien)", _files.Length);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            ctx.Report(p => p.FilesTotal = _files.Length);
            if (_files.Length == 0) return;
            // die Werkzeuge noch einmal, hier im Hintergrund (der Zwischenspeicher der Oberfläche kann veraltet sein)
            if (pdf.Unavailable() is { } missing)
            {
                AddIssue(new JobIssue(_files[0], missing));
                throw new JobAbortedException();
            }
            foreach (string path in _files)
            {
                await ctx.WaitIfPausedAsync().ConfigureAwait(false);
                ctx.Report(p => p.CurrentFile = path);
                try
                {
                    await RecognizeOneAsync(path, ctx).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (PdfToolsUnavailableException e)
                {
                    // nicht die Datei ist schuld, und mit der nächsten ginge es ebenso nicht weiter
                    AddIssue(new JobIssue(path, e.Message));
                    throw new JobAbortedException();
                }
                catch (OcrException e)
                {
                    AddIssue(new JobIssue(path, e.Message));
                }
                catch (Exception e) when (JobErrors.Classify(e, path) is { } fe)
                {
                    AddIssue(new JobIssue(path, fe.Message));
                }
                ctx.Report(p => p.FilesDone++);
            }
        }

        async Task RecognizeOneAsync(string path, JobContext ctx)
        {
            FileEntry? before = fs.Stat(path);
            if (before == null || before.IsDir)
            {
                AddIssue(new JobIssue(path, L.T("Nicht (mehr) vorhanden")));
                return;
            }
            string sha = await HashAsync(path, ctx).ConfigureAwait(false);
            // schon erkannt (Text oder Vermerk „kein Text“) – auch unter anderem Namen: nicht noch einmal
            if (store.Has(sha) || (store.IsBlank(sha) && !retryBlank))
            {
                Interlocked.Increment(ref _skipped);
                return;
            }
            IReadOnlyList<string> pages = await pdf.RecognizePagesAsync(path, o, ctx.Token).ConfigureAwait(false);
            FileEntry? after = fs.Stat(path);
            if (after == null || after.IsDir || after.Size != before.Size || after.ModifiedUtc != before.ModifiedUtc)
            {
                AddIssue(new JobIssue(path, L.T("Die Datei hat sich während der Texterkennung geändert – nicht gemerkt.")));
                return;
            }
            if (!pages.Any(p => p.Any(char.IsLetterOrDigit)))
            {
                // kein Fehler: erkannt wurde, es war nur nichts zu lesen. Vermerk statt Text (ein leerer Text hielte der Index für gelesen)
                store.WriteBlank(sha, o.Languages);
                Interlocked.Increment(ref _blank);
                return;
            }
            store.Write(sha, pages);
            Interlocked.Increment(ref _recognized);
        }

        async Task<string> HashAsync(string path, JobContext ctx)
        {
            using Stream s = fs.OpenRead(path);
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(s, ctx.Token).ConfigureAwait(false));
        }
    }
}
