using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// PDF-Werkzeuge ohne PDF: Prüfung und Texterkennung nach Vorgabe je Dateiname (ohne Groß-/Kleinschreibung). Vorgabe für unbekannte
    /// Namen: Prüfung Ok (eine Seite), Texterkennung hängt <see cref="OcrMarker"/> an die Bytes der Quelle (das Ergebnis hat eine andere
    /// SHA-256); bei <see cref="OcrResult.LeftUnchanged"/> werden die Bytes unverändert übernommen. Liest und schreibt am echten Dateisystem
    /// (nur für Tests mit Temp-Ordnern); das Ziel wird wie beim echten Werkzeug nur neu angelegt, nie überschrieben.
    /// </summary>
    public sealed class FakePdfTools : IPdfTools
    {
        public static readonly byte[] OcrMarker = Encoding.ASCII.GetBytes("\n%texterkannt\n");

        readonly object _lock = new();
        readonly Dictionary<string, PdfCheck> _checks = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Exception> _inspectThrows = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Exception> _ocrThrows = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, OcrResult> _results = new(StringComparer.OrdinalIgnoreCase);
        readonly List<string> _inspected = new(), _ocrSources = new(), _ocrTargets = new();
        int _unavailableCalls;

        /// <summary>Antwort von <see cref="Unavailable"/>; null = alles bereit.</summary>
        public string? UnavailableMessage { get; set; }

        public static PdfCheck Ok(bool signed = false, string? eInvoiceXml = null, bool rightsProtected = false)
            => new(PdfVerdict.Ok, "", 1, rightsProtected, signed, false, eInvoiceXml);

        public static PdfCheck Rejected(PdfVerdict verdict, string detail) => new(verdict, detail, 0, false, false, false, null);

        public FakePdfTools Check(string name, PdfCheck check) { lock (_lock) _checks[name] = check; return this; }

        public FakePdfTools InspectThrows(string name, Exception? e) { lock (_lock) { if (e == null) _inspectThrows.Remove(name); else _inspectThrows[name] = e; } return this; }

        public FakePdfTools OcrThrows(string name, Exception? e) { lock (_lock) { if (e == null) _ocrThrows.Remove(name); else _ocrThrows[name] = e; } return this; }

        public FakePdfTools Result(string name, OcrResult r) { lock (_lock) _results[name] = r; return this; }

        public IReadOnlyList<string> Inspected { get { lock (_lock) return _inspected.ToArray(); } }
        public IReadOnlyList<string> OcrSources { get { lock (_lock) return _ocrSources.ToArray(); } }
        public IReadOnlyList<string> OcrTargets { get { lock (_lock) return _ocrTargets.ToArray(); } }
        public int UnavailableCalls { get { lock (_lock) return _unavailableCalls; } }

        /// <summary>Einstellungen der letzten Texterkennung.</summary>
        public OcrOptions? LastOptions { get; private set; }

        /// <summary>Gesetzt: <see cref="RenderPagesPngAsync"/> liefert diese Bilder (höchstens maxPages); null = Kerntests zeichnen keine Seiten.</summary>
        public IReadOnlyList<byte[]>? PageImages { get; set; }

        /// <summary>Aufrufe von <see cref="RenderPagesPngAsync"/>: Pfad, Seiten, dpi, längste Seite.</summary>
        public List<(string Path, int MaxPages, int Dpi, int MaxSide)> Rendered { get; } = new();

        public Task<PdfCheck> InspectAsync(string path, long maxBytes, int maxPages, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(path);
            lock (_lock)
            {
                _inspected.Add(path);
                if (_inspectThrows.TryGetValue(name, out Exception? e)) throw e;
                if (!File.Exists(path)) throw new FsException(FsError.NotFound, path, "Nicht (mehr) vorhanden");
                return Task.FromResult(_checks.TryGetValue(name, out PdfCheck? c) ? c : Ok());
            }
        }

        public Task<OcrResult> MakeSearchableAsync(string source, string target, OcrOptions o, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(source);
            OcrResult r;
            lock (_lock)
            {
                _ocrSources.Add(source);
                _ocrTargets.Add(target);
                LastOptions = o;
                if (_ocrThrows.TryGetValue(name, out Exception? e)) throw e;
                r = _results.TryGetValue(name, out OcrResult? x) ? x : new OcrResult("Text von " + name, true, [], [], false, false);
            }
            byte[] data = File.ReadAllBytes(source);
            using (var fs = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(data);
                if (!r.LeftUnchanged) fs.Write(OcrMarker);
            }
            return Task.FromResult(r);
        }

        public Task<IReadOnlyList<byte[]>> RenderPagesPngAsync(string path, int maxPages, int dpi, int maxSide, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_lock)
            {
                if (PageImages is not { } pages) throw new NotSupportedException("Kerntests zeichnen keine Seiten.");
                Rendered.Add((path, maxPages, dpi, maxSide));
                return Task.FromResult<IReadOnlyList<byte[]>>(pages.Take(maxPages).ToArray());
            }
        }

        public string? Unavailable()
        {
            lock (_lock)
            {
                _unavailableCalls++;
                return UnavailableMessage;
            }
        }
    }
}
